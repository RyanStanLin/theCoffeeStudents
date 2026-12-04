import { useCallback, useEffect, useState, type FormEvent } from 'react';
import { ImageIcon, LockIcon } from '@primer/octicons-react';
import { AutoLayout, Banner, Button, FormField, Heading, Spinner, Text, TextInput } from 'polyui';
import { api, ApiError, errorMessage, json, readViewerToken, saveViewerToken, type AccessStatus } from './api';
import { ViewerDirectory } from './viewer-directory';

export function ViewerPage() {
  const [token, setToken] = useState(readViewerToken);
  const [access, setAccess] = useState<AccessStatus>();
  const [connectionError, setConnectionError] = useState('');
  const [check, setCheck] = useState(0);
  const [busy, setBusy] = useState(false);
  const [unlockError, setUnlockError] = useState('');

  const refreshAccess = useCallback(() => setCheck((value) => value + 1), []);

  useEffect(() => {
    const sync = (event: StorageEvent) => {
      if (event.key === 'photoviewer.visitor' || event.key === null) setToken(readViewerToken());
    };
    window.addEventListener('focus', refreshAccess);
    window.addEventListener('storage', sync);
    return () => {
      window.removeEventListener('focus', refreshAccess);
      window.removeEventListener('storage', sync);
    };
  }, [refreshAccess]);

  useEffect(() => {
    const controller = new AbortController();
    void api<AccessStatus>('/api/access/status', { signal: controller.signal }, token).then((status) => {
      setConnectionError('');
      setAccess(status);
      if (!status.canView && token) {
        saveViewerToken('');
        setToken('');
      }
    }, (error: unknown) => {
      if (!controller.signal.aborted) setConnectionError(errorMessage(error));
    });
    return () => controller.abort();
  }, [token, check]);

  async function unlock(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setUnlockError('');
    const form = event.currentTarget;
    const passcode = String(new FormData(form).get('passcode'));
    try {
      const result = await api<{ token: string }>('/api/access/unlock', json('POST', { passcode }));
      saveViewerToken(result.token);
      setToken(result.token);
      form.reset();
    } catch (error) {
      if (error instanceof ApiError && error.status === 409) refreshAccess();
      else setUnlockError(error instanceof ApiError && error.status === 401 ? '访客密码错误。' : errorMessage(error));
    } finally {
      setBusy(false);
    }
  }

  if (access?.canView) return <ViewerDirectory token={token} onUnauthorized={refreshAccess} />;

  return (
    <AutoLayout as="main" withoutAnimation width={{ fixed: '100%' }} className="viewer gate-page center-page"
      direction="vertical" horizontalAlignment="center" verticalAlignment="center"
      padding="var(--pk-space-5)">
      <AutoLayout as="section" className="view-gate" width="fill" maxWidth="var(--pk-settings-width)"
        direction="vertical" horizontalAlignment="center" gap="var(--pk-space-6)">
        <Heading level={1} variant="display-4-condensed">PhotoViewer</Heading>
        {connectionError ? (
          <Banner tone="critical" title="无法读取访问状态" description={connectionError}
            actionLabel="重试" onAction={refreshAccess} />
        ) : access ? (
          <AutoLayout as="form" aria-label="访客访问" direction="vertical" width="fill" maxWidth={380}
            gap="var(--pk-space-4)" onSubmit={unlock}>
            <Text as="p" color="secondary">输入访客密码后即可查询照片。</Text>
            <FormField label="访客密码" required error={unlockError || undefined}>
              {(field) => <TextInput {...field} aria-invalid={field['aria-invalid']} invalid={Boolean(unlockError)}
                name="passcode" type="password" maxLength={128} autoComplete="current-password"
                leadingVisual={LockIcon} required disabled={busy} />}
            </FormField>
            <Button type="submit" variant="primary" depth leadingVisual={ImageIcon} loading={busy} disabled={busy}>解锁查询</Button>
          </AutoLayout>
        ) : <Spinner label="正在检查访问权限" />}
      </AutoLayout>
    </AutoLayout>
  );
}
