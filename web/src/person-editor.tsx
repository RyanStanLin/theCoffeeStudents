import { useState } from 'react';
import { ImageIcon, TrashIcon } from '@primer/octicons-react';
import { AutoLayout, Avatar, Banner, Button, Drawer, FormField, Heading, Modal, Text, TextInput } from 'polyui';
import { api, json, type Person, type PersonFields } from './api';
import { useMutation } from './use-mutation';

export interface EditorState {
  open: boolean;
  instance: number;
  photoRevision: number;
  person?: Person;
}

const fields = [
  { name: 'name', label: '姓名', required: true, maxLength: 120 },
  { name: 'englishName', label: '英文名', required: false, maxLength: 120 },
  { name: 'gender', label: '性别', required: true, maxLength: 40 },
  { name: 'grade', label: '年级', required: true, maxLength: 40 },
  { name: 'birthDate', label: '出生日期', required: true },
] as const;
const acceptedPhotos = 'image/jpeg,image/png,image/webp';

function readFields(data: FormData): PersonFields {
  function value(name: string) {
    return String(data.get(name) ?? '').trim();
  }
  return {
    name: value('name'),
    englishName: value('englishName') || null,
    gender: value('gender'),
    grade: value('grade'),
    birthDate: value('birthDate'),
  };
}

export function PersonEditor({ editor, onClose, onSaved, onUnauthorized }: {
  editor: EditorState;
  onClose: () => void;
  onSaved: (message: string) => void;
  onUnauthorized: () => void;
}) {
  const [deleteOpen, setDeleteOpen] = useState(false);
  const operation = useMutation(onUnauthorized);
  const person = editor.person;
  const endpoint = '/api/people' + (person ? '/' + person.id : '');
  const closeEditor = () => {
    if (operation.busy) return;
    operation.clearError();
    onClose();
  };

  return (
    <>
      <Drawer open={editor.open} onClose={closeEditor} title={person ? '编辑人员' : '新增人员'}>
        <AutoLayout key={editor.instance} direction="vertical" width={{ fixed: '100%' }} gap="var(--pk-space-6)">
          {person && (
            <AutoLayout verticalAlignment="center" gap="var(--pk-space-3)">
              <Avatar src={person.photo.previewUrl + '?v=' + editor.photoRevision} alt="" size="2xl" shape="square"
                fallback={Array.from(person.name)[0]} bgColor={person.photo.dominantColor} />
              <Heading level={2} variant="heading-3-strong">{person.name}</Heading>
            </AutoLayout>
          )}
          {operation.error && !deleteOpen && <Banner tone="critical" title="操作未完成" description={operation.error} />}
          <AutoLayout as="form" aria-label="人员资料" direction="vertical" width="fill" gap="var(--pk-space-4)"
            onSubmit={(event) => {
              event.preventDefault();
              const data = new FormData(event.currentTarget);
              if (!person) {
                const photo = data.get('photo');
                if (photo instanceof File && photo.size > 20 * 1024 * 1024) {
                  void operation.perform(async () => { throw new Error('单张照片最多 20 MiB。'); });
                  return;
                }
              }
              void operation.perform(async () => {
                const request = person ? json('PUT', readFields(data)) : { method: 'POST', body: data };
                await api<Person>(endpoint, request);
                onSaved(person ? '人员资料已保存' : '人员已新增');
              });
            }}>
            {fields.map(({ name, label, required, ...limits }) => (
              <FormField key={name} label={label} required={required}>
                {(field) => <TextInput {...field} {...limits} name={name} type={name === 'birthDate' ? 'date' : 'text'}
                  defaultValue={person?.[name] ?? ''} required={required} disabled={operation.busy} />}
              </FormField>
            ))}
            {!person && (
              <FormField label="照片" required hint="JPEG、PNG 或 WebP，单张最多 20 MiB。">
                {(field) => <TextInput {...field} name="photo" type="file" accept={acceptedPhotos}
                  required disabled={operation.busy} />}
              </FormField>
            )}
            <Button variant="primary" depth type="submit" loading={operation.busy} disabled={operation.busy}>
              {person ? '保存资料' : '新增人员'}
            </Button>
          </AutoLayout>

          {person && (
            <>
              <AutoLayout as="form" aria-label="更换照片" direction="vertical" width="fill" gap="var(--pk-space-3)"
                onSubmit={(event) => {
                  event.preventDefault();
                  const data = new FormData(event.currentTarget);
                  void operation.perform(async () => {
                    const photo = data.get('photo');
                    if (photo instanceof File && photo.size > 20 * 1024 * 1024) throw new Error('单张照片最多 20 MiB。');
                    await api<Person>(endpoint + '/photo', { method: 'PUT', body: data });
                    onSaved('照片已替换');
                  });
                }}>
                <FormField label="新照片" required hint="JPEG、PNG 或 WebP，单张最多 20 MiB。">
                  {(field) => <TextInput {...field} name="photo" type="file" accept={acceptedPhotos}
                    required disabled={operation.busy} />}
                </FormField>
                <Button type="submit" size="lg" variant="outline" leadingVisual={ImageIcon}
                  loading={operation.busy} disabled={operation.busy}>更换照片</Button>
              </AutoLayout>
              <Button variant="critical" size="lg" leadingVisual={TrashIcon} disabled={operation.busy}
                onClick={() => { operation.clearError(); setDeleteOpen(true); }}>删除人员</Button>
            </>
          )}
        </AutoLayout>
      </Drawer>
      <Modal open={deleteOpen} onClose={() => {
        if (!operation.busy) { setDeleteOpen(false); operation.clearError(); }
      }} title="删除人员" size="sm">
        <AutoLayout direction="vertical" width={{ fixed: '100%' }} gap="var(--pk-space-4)">
          <Text as="p">将永久删除 {person?.name} 的资料、原图和预览。</Text>
          {operation.error && <Banner tone="critical" title="删除失败" description={operation.error} />}
          <AutoLayout width="fill" horizontalAlignment="trailing" gap="var(--pk-space-2)" wrap>
            <Button size="lg" variant="ghost" onClick={() => {
              setDeleteOpen(false);
              operation.clearError();
            }} disabled={operation.busy}>取消</Button>
            <Button size="lg" variant="critical" loading={operation.busy} disabled={operation.busy}
              onClick={() => void operation.perform(async () => {
                await api<void>(endpoint, { method: 'DELETE' });
                setDeleteOpen(false);
                onSaved('人员和照片已删除');
              })}>确认删除</Button>
          </AutoLayout>
        </AutoLayout>
      </Modal>
    </>
  );
}
