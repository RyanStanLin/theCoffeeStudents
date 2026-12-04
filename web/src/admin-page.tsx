import { useCallback, useEffect, useState } from 'react';
import { ArrowLeftIcon, KeyIcon, SignOutIcon } from '@primer/octicons-react';
import {
  AutoLayout, Banner, Button, FormField, Heading, SmoothSurface, Spinner, Text, TextInput, UnderlineNav,
} from 'polyui';
import { api, authenticateWithPasskey, errorMessage, type AccessStatus, type PasskeyAction } from './api';
import { useMutation } from './use-mutation';
import { AdminPeople } from './admin-people';
import { AdminImport } from './admin-import';
import { AdminAccess } from './admin-access';
import { AdminExport } from './admin-export';

const tabs = [
  { id: 'people', label: '人员档案' },
  { id: 'import', label: '批量导入' },
  { id: 'export', label: '批量导出' },
  { id: 'access', label: '访问设置' },
];

export default function AdminPage() {
  const [session, setSession] = useState<{ registered: boolean; access: AccessStatus }>();
  const [loadError, setLoadError] = useState('');
  const [section, setSection] = useState('people');
  const [reset, setReset] = useState(false);
  const [revision, setRevision] = useState(0);
  const operation = useMutation();

  const readSession = useCallback(async (signal?: AbortSignal) => {
    const [status, access] = await Promise.all([
      api<{ registered: boolean }>('/api/admin/status', { signal }),
      api<AccessStatus>('/api/access/status', { signal }),
    ]);
    if (signal?.aborted) return;
    setSession({ registered: status.registered, access });
    setLoadError('');
  }, []);

  const refresh = useCallback(() => {
    void readSession().catch((error: unknown) => setLoadError(errorMessage(error)));
  }, [readSession]);

  useEffect(() => {
    const controller = new AbortController();
    void readSession(controller.signal).catch((error: unknown) => {
      if (!controller.signal.aborted) setLoadError(errorMessage(error));
    });
    return () => controller.abort();
  }, [readSession]);

  async function authenticate(action: PasskeyAction, key = '') {
    await operation.perform(async () => {
      await authenticateWithPasskey(action, key);
      setReset(false);
      await readSession();
    });
  }

  function logout() {
    void operation.perform(async () => {
      await api<void>('/api/admin/logout', { method: 'POST' });
      setSession((previous) => previous && {
        ...previous,
        access: { ...previous.access, isAdministrator: false },
      });
      setSection('people');
      await readSession();
    });
  }

  const signedIn = session?.access.isAdministrator;
  const needsKey = !session?.registered || reset;
  const panels = session && (
    <>
      <AutoLayout withoutAnimation direction="vertical" width={{ fixed: '100%' }}
        gap="var(--pk-space-4)" hidden={section !== 'people'}>
        <AdminPeople revision={revision} onUnauthorized={refresh}
          onChanged={() => setRevision((value) => value + 1)} />
      </AutoLayout>
      <AutoLayout withoutAnimation direction="vertical" width={{ fixed: '100%' }}
        gap="var(--pk-space-4)" hidden={section !== 'import'}>
        <AdminImport onUnauthorized={refresh} onImported={() => setRevision((value) => value + 1)} />
      </AutoLayout>
      <AutoLayout withoutAnimation direction="vertical" width={{ fixed: '100%' }} hidden={section !== 'export'}>
        <AdminExport />
      </AutoLayout>
      <AutoLayout withoutAnimation direction="vertical" width={{ fixed: '100%' }} hidden={section !== 'access'}>
        <AdminAccess enabled={session.access.passcodeEnabled} onUnauthorized={refresh} onChanged={readSession} />
      </AutoLayout>
    </>
  );

  return (
    <AutoLayout as="main" withoutAnimation direction="vertical" width={{ fixed: '100%' }} horizontalAlignment="center"
      padding={{ horizontal: 'var(--admin-inset)', vertical: 'var(--pk-space-8)' }}
      gap="var(--pk-space-8)" className="admin-page">
      <AutoLayout as="header" width={{ fixed: '100%' }} maxWidth={1120} gap="auto"
        wrap crossGap="var(--pk-space-3)" verticalAlignment="center">
        <Heading level={1} variant="heading-2-strong">PhotoViewer 管理</Heading>
        <AutoLayout gap="var(--pk-space-2)" wrap>
          <Button as="a" href="/" size="lg" variant="ghost" leadingVisual={ArrowLeftIcon}>查询端</Button>
          {signedIn && <Button size="lg" variant="outline" leadingVisual={SignOutIcon} onClick={logout}
            loading={operation.busy} disabled={operation.busy}>退出登录</Button>}
        </AutoLayout>
      </AutoLayout>

      <AutoLayout direction="vertical" width={{ fixed: '100%' }} maxWidth={1120} gap="var(--pk-space-4)">
        {loadError && <Banner tone="critical" title="无法读取管理员状态" description={loadError}
          actionLabel="重试" onAction={refresh} />}
        {operation.error && <Banner tone="critical" title="操作未完成" description={operation.error}
          onDismiss={operation.clearError} />}
        {!session && !loadError && <Spinner label="正在读取管理员状态" />}
        {session && !signedIn && (
          <AutoLayout width="fill" horizontalAlignment="center" padding={{ top: 'var(--pk-space-8)' }}>
            <AutoLayout.Item width="fill" maxWidth={480}>
              <SmoothSurface radius="xl" border padding="6">
                <AutoLayout as="form" direction="vertical" width={{ fixed: '100%' }} gap="var(--pk-space-5)"
                  onSubmit={(event) => {
                    event.preventDefault();
                    const key = String(new FormData(event.currentTarget).get('deployKey') ?? '');
                    void authenticate(reset ? 'reset' : session.registered ? 'login' : 'register', key);
                  }}>
                  <AutoLayout direction="vertical" width="fill" gap="var(--pk-space-2)">
                    <Heading level={2} variant="heading-3-strong">
                      {reset ? '重置管理员 Passkey' : needsKey ? '注册管理员 Passkey' : '管理员登录'}
                    </Heading>
                    <Text as="p" color="secondary">
                      {reset ? '成功后旧 Passkey 和旧会话将失效。'
                        : needsKey ? '使用部署密钥注册本装置的 Passkey。'
                        : '使用先前登记的 Passkey 登录。'}
                    </Text>
                  </AutoLayout>
                  {needsKey && (
                    <AutoLayout.Item width="fill">
                      <FormField label="部署密钥" required>
                        {(field) => <TextInput {...field} name="deployKey" type="password" required
                          maxLength={1024} autoComplete="off" leadingVisual={KeyIcon} disabled={operation.busy} />}
                      </FormField>
                    </AutoLayout.Item>
                  )}
                  <AutoLayout width="fill" gap="var(--pk-space-2)" wrap>
                    <Button type="submit" variant="primary" depth leadingVisual={KeyIcon}
                      loading={operation.busy} disabled={operation.busy}>
                      {reset ? '重置 Passkey' : needsKey ? '注册 Passkey' : '使用 Passkey 登录'}
                    </Button>
                    {session.registered && (
                      <Button variant="ghost" disabled={operation.busy} onClick={() => {
                        operation.clearError();
                        setReset(!reset);
                      }}>{reset ? '返回登录' : '重置 Passkey'}</Button>
                    )}
                  </AutoLayout>
                </AutoLayout>
              </SmoothSurface>
            </AutoLayout.Item>
          </AutoLayout>
        )}
        {signedIn && session && (
          <AutoLayout direction="vertical" width="fill" gap="var(--pk-space-6)">
            <AutoLayout.Item width="fill">
              <UnderlineNav className="admin-underline-nav" items={tabs} activeId={section}
                onSelect={setSection} ariaLabel="管理功能" />
            </AutoLayout.Item>
            {panels}
          </AutoLayout>
        )}
      </AutoLayout>
    </AutoLayout>
  );
}
