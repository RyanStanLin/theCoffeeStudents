import { useEffect, useRef, useState } from 'react';
import { FileZipIcon, FileDirectoryIcon, UploadIcon } from '@primer/octicons-react';
import { AutoLayout, Banner, Button, FormField, Heading, SegmentedControl, SmoothSurface, Text, TextInput } from 'polyui';
import { ApiError, type BatchResult } from './api';
import {
  cancelBatchUpload, completeBatchUpload, findPendingBatchUpload, finishBatchUpload, startBatchUpload, type BatchUpload,
} from './batch-upload';
import { useMutation } from './use-mutation';

const modes = [
  { id: 'zip', label: 'ZIP 文件', icon: FileZipIcon },
  { id: 'folder', label: '文件夹', icon: FileDirectoryIcon },
];

export function AdminImport({ onImported, onUnauthorized }: {
  onImported: () => void; onUnauthorized: () => void;
}) {
  const [mode, setMode] = useState('zip');
  const [result, setResult] = useState<BatchResult>();
  const [progress, setProgress] = useState(0);
  const [pending, setPending] = useState<string | null>(null);
  const staged = useRef<BatchUpload>(null);
  const operation = useMutation(onUnauthorized);
  const folder = mode === 'folder';

  useEffect(() => {
    const controller = new AbortController();
    void findPendingBatchUpload(controller.signal).then(({ id }) => setPending(id), () => {});
    return () => controller.abort();
  }, []);

  function resumePending(id: string) {
    void operation.perform(async () => {
      setResult(undefined);
      setProgress(100);
      const imported = await completeBatchUpload(id);
      setPending(null);
      setResult(imported);
      onImported();
    });
  }

  function discardUpload() {
    const upload = staged.current;
    staged.current = null;
    if (upload) void cancelBatchUpload(upload).catch(() => {});
    setProgress(0);
  }

  return (
    <AutoLayout as="section" aria-labelledby="batch-heading" direction="vertical" width="fill" maxWidth={680}
      gap="var(--pk-space-4)">
      <Heading level={2} id="batch-heading" variant="heading-3-strong">批量导入</Heading>
      <AutoLayout.Item as={SmoothSurface} width="fill" radius="xl" border padding="5">
        <AutoLayout direction="vertical" width={{ fixed: '100%' }} gap="var(--pk-space-4)">
          <Text as="p" color="secondary">
            每批最多 2,000 人。请在根目录放置 batch.json，并把清单引用的照片放在 img/ 下。清单和图片共限 512 MiB。
          </Text>
          {pending && !staged.current && (
            <Button type="button" variant="outline" disabled={operation.busy} onClick={() => resumePending(pending)}>
              {operation.busy ? '正在导入' : '继续已上传的批次'}
            </Button>
          )}
          <SegmentedControl options={modes} value={mode} ariaLabel="导入方式" onChange={(next) => {
            if (operation.busy || next === mode) return;
            discardUpload();
            setResult(undefined);
            operation.clearError();
            setMode(next);
          }} />
          <AutoLayout as="form" key={mode} aria-label={folder ? '导入文件夹' : '导入 ZIP'} direction="vertical"
            width="fill" gap="var(--pk-space-4)" onSubmit={(event) => {
              event.preventDefault();
              const form = event.currentTarget;
              const files = (form.elements.namedItem('upload') as HTMLInputElement).files;
              if (!files?.length) return;
              void operation.perform(async () => {
                setResult(undefined);
                try {
                  const upload = staged.current ?? await startBatchUpload(files, folder);
                  staged.current = upload;
                  const imported = await finishBatchUpload(upload, setProgress);
                  staged.current = null;
                  if (pending === upload.id) setPending(null);
                  setResult(imported);
                  form.reset();
                  onImported();
                } catch (error) {
                  if (error instanceof ApiError && [400, 404, 413, 415].includes(error.status)) {
                    discardUpload();
                  }
                  throw error;
                }
              });
            }}>
            <FormField label={folder ? '选择批次文件夹' : '选择 ZIP 文件'} required>
              {(field) => <TextInput {...field} name="upload" type="file" required disabled={operation.busy} onChange={discardUpload}
                accept={folder ? undefined : '.zip,application/zip'}
                {...(folder ? { webkitdirectory: '', multiple: true } : {})} />}
            </FormField>
            <Button type="submit" size="lg" variant="primary" depth leadingVisual={UploadIcon} loading={operation.busy}
              disabled={operation.busy}>{operation.busy ?
                progress === 100 ? '正在导入' : '正在上传 ' + progress + '%' : staged.current ? '继续导入' : '开始导入'}</Button>
          </AutoLayout>
        </AutoLayout>
      </AutoLayout.Item>
      {operation.error && <Banner tone="critical" title="导入失败" description={operation.error} />}
      {result && <Banner tone="success" title={
        <Text variant="body-3-strong">{'已导入 ' + result.count + ' 人'}</Text>
      } />}
    </AutoLayout>
  );
}
