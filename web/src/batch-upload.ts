import { api, ApiError, json, type BatchResult } from './api';

const endpoint = '/api/import/uploads';

export interface BatchUpload {
  id: string;
  chunkBytes: number;
  payload: Blob;
  sent: number;
}

export async function startBatchUpload(files: FileList, folder: boolean): Promise<BatchUpload> {
  const selected = folder ? Array.from(files) : [files[0]];
  const parts = selected.map(file => {
    const path = file.webkitRelativePath;
    const slash = path.indexOf('/');
    if (folder && slash < 0) throw new Error('请选择包含 batch.json 的批次文件夹。');
    return { name: folder ? path.slice(slash + 1) : 'archive', length: file.size };
  });
  const upload = await api<{ id: string; chunkBytes: number }>(endpoint, json('POST', {
    format: folder ? 'folder' : 'zip',
    parts,
  }));
  return { ...upload, payload: new Blob(selected), sent: 0 };
}

export async function finishBatchUpload(upload: BatchUpload, onProgress: (value: number) => void): Promise<BatchResult> {
  onProgress(Math.floor(upload.sent / upload.payload.size * 100));
  while (upload.sent < upload.payload.size) {
    const index = upload.sent / upload.chunkBytes;
    const end = Math.min(upload.sent + upload.chunkBytes, upload.payload.size);
    const chunk = upload.payload.slice(upload.sent, end);
    await retry(() => api<void>(endpoint + '/' + upload.id + '/chunks/' + index, { method: 'PUT', body: chunk }));
    upload.sent = end;
    onProgress(Math.floor(end / upload.payload.size * 100));
  }
  return completeBatchUpload(upload.id);
}

export async function completeBatchUpload(id: string): Promise<BatchResult> {
  const url = endpoint + '/' + id;
  await retry(() => api<unknown>(url + '/complete', { method: 'POST' }));
  for (;;) {
    const { result } = await retry(() => api<{ result: BatchResult | null }>(url + '/status'));
    if (result) return result;
    await new Promise(resolve => setTimeout(resolve, 1500));
  }
}

export function findPendingBatchUpload(signal: AbortSignal) {
  return api<{ id: string | null }>(endpoint + '/pending', { signal });
}

export function cancelBatchUpload(upload: BatchUpload) {
  return api<void>(endpoint + '/' + upload.id, { method: 'DELETE' });
}

async function retry<T>(send: () => Promise<T>): Promise<T> {
  for (const delay of [1000, 2000]) {
    try {
      return await send();
    } catch (error) {
      if (error instanceof ApiError && ![502, 503, 504, 524].includes(error.status)) throw error;
      await new Promise(resolve => setTimeout(resolve, delay));
    }
  }
  return send();
}
