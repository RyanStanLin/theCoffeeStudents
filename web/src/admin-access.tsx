import { useRef, useState } from 'react';
import { KeyIcon, ShieldLockIcon } from '@primer/octicons-react';
import {
  AutoLayout, Badge, Banner, Button, FormField, Heading, Modal, SettingsGroup, SettingsRow, Text, TextInput,
} from 'polyui';
import { api, json } from './api';
import { useMutation } from './use-mutation';

export function AdminAccess({ enabled, onChanged, onUnauthorized }: {
  enabled: boolean; onChanged: () => Promise<void>; onUnauthorized: () => void;
}) {
  const [action, setAction] = useState<'set' | 'disable' | null>(null);
  const [notice, setNotice] = useState('');
  const passcodeForm = useRef<HTMLFormElement>(null);
  const operation = useMutation(onUnauthorized);

  function close() {
    if (!operation.busy) {
      passcodeForm.current?.reset();
      operation.clearError();
      setAction(null);
    }
  }

  function open(next: 'set' | 'disable') {
    operation.clearError();
    setAction(next);
  }

  return (
    <AutoLayout as="section" aria-labelledby="access-heading" direction="vertical" width="fill" maxWidth={680}
      gap="var(--pk-space-4)">
      <Heading level={2} id="access-heading" variant="heading-3-strong">访问设置</Heading>
      {notice && <Banner tone="success" title={notice} onDismiss={() => setNotice('')} />}
      <SettingsGroup title="访客权限" description="控制谁能查询名单和打开照片。">
        <SettingsRow label="访客密码" icon={ShieldLockIcon} control={() => (
          <Badge variant={enabled ? 'yes' : 'neutral'} condensed={false}>{enabled ? '已启用' : '开放查询'}</Badge>
        )} />
        <SettingsRow label={enabled ? '更换访客密码' : '设置访客密码'} icon={KeyIcon}
          aria-haspopup="dialog" onClick={() => open('set')} />
        {enabled && <SettingsRow label="关闭密码保护" destructive aria-haspopup="dialog" onClick={() => open('disable')} />}
      </SettingsGroup>

      <Modal open={action === 'set'} onClose={close} title={enabled ? '更换访客密码' : '设置访客密码'} size="sm">
        <AutoLayout as="form" ref={passcodeForm} aria-label="设置访客密码" direction="vertical" width={{ fixed: '100%' }}
          gap="var(--pk-space-4)" onSubmit={(event) => {
            event.preventDefault();
            const form = event.currentTarget;
            const passcode = String(new FormData(form).get('passcode') ?? '');
            void operation.perform(async () => {
              await api<void>('/api/access/passcode', json('PUT', { passcode }));
              await onChanged();
              form.reset();
              setAction(null);
              setNotice('访客密码已保存');
            });
          }}>
          <FormField label="新访客密码" hint={enabled ? '旧密码和之前发放的访客令牌将失效。' : undefined} required>
            {(field) => <TextInput {...field} name="passcode" type="password" required maxLength={128}
              autoComplete="new-password" disabled={operation.busy} />}
          </FormField>
          {operation.error && <Banner tone="critical" title="设置失败" description={operation.error} />}
          <Button type="submit" variant="primary" depth loading={operation.busy} disabled={operation.busy}>保存访客密码</Button>
        </AutoLayout>
      </Modal>
      <Modal open={action === 'disable'} onClose={close} title="关闭密码保护" size="sm">
        <AutoLayout direction="vertical" width={{ fixed: '100%' }} gap="var(--pk-space-4)">
          <Text as="p">关闭后，知道地址的人可以直接查询名单和照片。</Text>
          {operation.error && <Banner tone="critical" title="关闭失败" description={operation.error} />}
          <AutoLayout width="fill" horizontalAlignment="trailing" wrap gap="var(--pk-space-2)">
            <Button size="lg" variant="ghost" onClick={close} disabled={operation.busy}>取消</Button>
            <Button size="lg" variant="critical" loading={operation.busy} disabled={operation.busy}
              onClick={() => void operation.perform(async () => {
                await api<void>('/api/access/passcode', { method: 'DELETE' });
                await onChanged();
                setAction(null);
                setNotice('访客密码已关闭');
              })}>确认关闭</Button>
          </AutoLayout>
        </AutoLayout>
      </Modal>
    </AutoLayout>
  );
}
