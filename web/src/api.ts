export interface Photo {
  url: string;
  previewUrl: string;
  previewWidth: number;
  previewHeight: number;
  dominantColor: string;
}

export interface PersonFields {
  name: string;
  englishName: string | null;
  gender: string;
  grade: string;
  birthDate: string;
}

export interface Person extends PersonFields {
  id: number;
  photo: Photo;
}

export interface PeoplePage {
  people: Person[];
  nextOffset: number | null;
}

export interface PredictionMatch {
  person: Person;
  matchedField: 'name' | 'englishName' | 'pinyin';
  matchedValue: string;
  matchStart: number;
  matchLength: number;
}

export interface Prediction {
  query: string;
  completion: string | null;
  matches: PredictionMatch[];
}

export interface AccessStatus {
  passcodeEnabled: boolean;
  canView: boolean;
  isAdministrator: boolean;
}

export interface BatchResult {
  count: number;
  personIds: number[];
}

export class ApiError extends Error {
  constructor(readonly status: number, message: string) {
    super(message);
  }
}

export function errorMessage(error: unknown) {
  if (error instanceof DOMException && error.name === 'NotAllowedError') {
    return 'Passkey 操作已取消、超时，或当前装置没有可用的凭据。';
  }
  if (error instanceof ApiError && error.status === 429) {
    return '操作过于频繁，请稍后再试。';
  }
  return error instanceof Error ? error.message : '操作失败，请重试。';
}

async function request(path: string, init: RequestInit = {}, token = '') {
  const headers = new Headers(init.headers);
  if (token) headers.set('Authorization', 'Bearer ' + token);
  let response: Response;
  try {
    response = await fetch(path, { ...init, credentials: 'same-origin', headers });
  } catch (error) {
    if (init.signal?.aborted) throw error;
    throw new Error('无法连接服务器，请检查连接后重试。', { cause: error });
  }
  if (!response.ok) {
    const problem = await response.json().catch(() => null);
    throw new ApiError(response.status, problem?.detail ?? problem?.title ?? '请求失败（' + response.status + '）。');
  }
  return response;
}

export async function api<T>(path: string, init?: RequestInit, token?: string): Promise<T> {
  const response = await request(path, init, token);
  return response.status === 204 ? undefined as T : response.json() as Promise<T>;
}

export function json(method: string, body: object): RequestInit {
  return { method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) };
}

export function peoplePage(query: string, limit: number, offset: number, signal: AbortSignal, token?: string) {
  const params = new URLSearchParams({ q: query, limit: String(limit), offset: String(offset) });
  return api<PeoplePage>('/api/people?' + params, { signal }, token);
}

export function predict(query: string, limit: number, signal: AbortSignal, token: string) {
  const params = new URLSearchParams({ q: query, limit: String(limit) });
  return api<Prediction>('/api/predict?' + params, { signal }, token);
}

export async function readPhoto(path: string, signal: AbortSignal, token: string) {
  const response = await request(path, { signal }, token);
  return response.blob();
}

const viewerTokenKey = 'photoviewer.visitor';

export function readViewerToken() {
  try {
    return localStorage.getItem(viewerTokenKey) ?? '';
  } catch {
    return '';
  }
}

export function saveViewerToken(token: string) {
  try {
    if (token) localStorage.setItem(viewerTokenKey, token);
    else localStorage.removeItem(viewerTokenKey);
  } catch {
    // The current tab can still use the in-memory token.
  }
}

export type PasskeyAction = 'register' | 'login' | 'reset';

export async function authenticateWithPasskey(action: PasskeyAction, deployKey: string) {
  const publicKeyCredential = window.PublicKeyCredential;
  if (!publicKeyCredential?.parseCreationOptionsFromJSON ||
      !publicKeyCredential.parseRequestOptionsFromJSON ||
      !publicKeyCredential.prototype.toJSON) {
    throw new Error('请在支持 Passkey 的浏览器中，通过 HTTPS 或 localhost 打开管理端。');
  }

  const base = '/api/admin/passkey/' + action;
  const init = action === 'login' ? { method: 'POST' } : json('POST', { deployKey });
  const { challengeId, publicKey } = await api<{
    challengeId: string;
    publicKey: PublicKeyCredentialCreationOptionsJSON & PublicKeyCredentialRequestOptionsJSON;
  }>(base + '/options', init);

  const credential = action === 'login'
    ? await navigator.credentials.get({ publicKey: publicKeyCredential.parseRequestOptionsFromJSON(publicKey) })
    : await navigator.credentials.create({ publicKey: publicKeyCredential.parseCreationOptionsFromJSON(publicKey) });

  if (!(credential instanceof PublicKeyCredential)) throw new Error('浏览器未返回 Passkey。');
  await api<void>(base + '/verify', json('POST', { challengeId, credential: credential.toJSON() }));
}
