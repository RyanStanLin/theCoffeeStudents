import { useEffect, useState } from 'react';
import { ArrowLeftIcon, ArrowRightIcon, PencilIcon, PeopleIcon, PlusIcon } from '@primer/octicons-react';
import {
  AutoLayout, Avatar, Banner, Button, DataTable, EmptyState, Heading, SearchInput, Text,
  type DataColumn,
} from 'polyui';
import { ApiError, errorMessage, peoplePage, type PeoplePage, type Person } from './api';
import { PersonEditor, type EditorState } from './person-editor';

const pageSize = 20;
type PersonRow = Omit<Person, 'id'> & { id: string; person: Person };

export function AdminPeople({ revision, onChanged, onUnauthorized }: {
  revision: number; onChanged: () => void; onUnauthorized: () => void;
}) {
  const [input, setInput] = useState('');
  const [offset, setOffset] = useState(0);
  const [page, setPage] = useState<PeoplePage & { revision: number }>({
    people: [], nextOffset: null, revision,
  });
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [reload, setReload] = useState(0);
  const [notice, setNotice] = useState('');
  const [editor, setEditor] = useState<EditorState>({ open: false, instance: 0, photoRevision: revision });
  const query = input.trim();

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError('');
    const timer = window.setTimeout(async () => {
      try {
        const result = await peoplePage(query, pageSize, offset, controller.signal);
        if (controller.signal.aborted) return;
        if (offset && result.people.length === 0) {
          setOffset((value) => Math.max(0, value - pageSize));
        } else {
          setPage({ ...result, revision });
        }
      } catch (failure) {
        if (controller.signal.aborted) return;
        if (failure instanceof ApiError && failure.status === 401) onUnauthorized();
        setError(errorMessage(failure));
      } finally {
        if (!controller.signal.aborted) setLoading(false);
      }
    }, query && offset === 0 ? 150 : 0);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [query, offset, revision, reload, onUnauthorized]);

  function openEditor(person?: Person) {
    setEditor((previous) => ({
      open: true, instance: previous.instance + 1, photoRevision: page.revision, person,
    }));
  }

  function closeEditor() {
    setEditor((previous) => ({ ...previous, open: false }));
  }

  const rows = page.people.map((person) => ({ ...person, id: String(person.id), person }));
  const columns: DataColumn<PersonRow>[] = [
    {
      id: 'name', header: '姓名', render: (row) => (
        <AutoLayout as="span" verticalAlignment="center" gap="var(--pk-space-2)">
          <Avatar src={row.photo.previewUrl + '?v=' + page.revision} alt="" shape="square" size="md"
            fallback={Array.from(row.name)[0]} bgColor={row.photo.dominantColor} />
          <Text variant="body-3-strong">{row.name}</Text>
        </AutoLayout>
      ),
    },
    { id: 'englishName', header: '英文名', render: (row) => row.englishName ?? '—' },
    { id: 'grade', header: '年级', render: (row) => row.grade },
    { id: 'birthDate', header: '出生日期', render: (row) => <Text tabular>{row.birthDate}</Text> },
    {
      id: 'actions', header: '操作', align: 'end', render: (row) => (
        <Button size="md" variant="ghost" leadingVisual={PencilIcon}
          aria-label={'编辑 ' + row.name} onClick={() => openEditor(row.person)}>编辑</Button>
      ),
    },
  ];

  return (
    <>
      {notice && <Banner tone="success" title={notice} onDismiss={() => setNotice('')} />}
      {error && <Banner tone="critical" title="无法读取人员" description={error}
        actionLabel="重试" onAction={() => setReload((value) => value + 1)} />}
      <AutoLayout width="fill" verticalAlignment="center" gap="auto" wrap crossGap="var(--pk-space-3)">
        <Heading level={2} variant="heading-3-strong">人员档案</Heading>
        <Button size="lg" variant="primary" depth leadingVisual={PlusIcon} onClick={() => openEditor()}>新增人员</Button>
      </AutoLayout>
      <AutoLayout.Item width="fill" maxWidth={448}>
        <SearchInput value={input} onChange={(value) => {
          setInput(value);
          if (value.trim() !== query) setOffset(0);
        }} aria-label="搜索人员档案" placeholder="姓名、英文名或拼音" maxLength={120} shortcutHint="" />
      </AutoLayout.Item>
      <DataTable caption="人员档案" rows={rows} columns={columns} loading={loading} animateRows={false}
        transitionKey={query + ':' + offset} className="admin-data"
        emptyState={<EmptyState icon={PeopleIcon} title={query ? '没有匹配人员' : '暂无人员档案'}
          description={query ? undefined : '新增人员或使用批量导入。'} />}
        footer={page.people.length > 0 && (
          <AutoLayout width={{ fixed: '100%' }} verticalAlignment="center" wrap gap="var(--pk-space-3)">
            <Button size="md" variant="ghost" leadingVisual={ArrowLeftIcon} disabled={offset === 0 || loading}
              onClick={() => setOffset(Math.max(0, offset - pageSize))}>上一页</Button>
            <Text variant="body-4-regular" color="secondary" aria-live="polite">
              {offset + 1}–{offset + page.people.length}
            </Text>
            <Button size="md" variant="ghost" trailingVisual={ArrowRightIcon} disabled={page.nextOffset == null || loading}
              onClick={() => { if (page.nextOffset != null) setOffset(page.nextOffset); }}>下一页</Button>
          </AutoLayout>
        )} />
      <PersonEditor editor={editor} onClose={closeEditor} onUnauthorized={onUnauthorized}
        onSaved={(message) => {
          closeEditor();
          setNotice(message);
          onChanged();
        }} />
    </>
  );
}
