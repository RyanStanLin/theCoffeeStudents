import { useEffect, useRef, useState, type CSSProperties, type KeyboardEvent } from 'react';
import {
  ArrowRightIcon, ChevronRightIcon, ImageIcon, InfoIcon, PersonIcon, SearchIcon,
} from '@primer/octicons-react';
import {
  AnimatedNumber, AutoLayout, Avatar, Banner, Button, EmptyState, Heading, IconButton,
  Modal, MorphText, SearchInput, Spinner, Text, type ButtonColors,
} from 'polyui';
import { api, ApiError, errorMessage, type Person } from './api';
import { useDirectory } from './use-directory';
import { usePhotoUrls } from './use-photo-urls';
import cover from './assets/studio-backdrop.webp';

const heroColors: ButtonColors = {
  background: 'var(--viewer-glass)',
  foreground: 'var(--pk-color-fixed-white)',
  border: 'var(--viewer-border)',
  focus: 'var(--pk-color-fixed-white)',
};
const rowColors: ButtonColors = { ...heroColors, background: 'transparent', border: 'transparent' };
const primaryColors: ButtonColors = {
  background: 'var(--pk-color-fixed-white)',
  foreground: 'var(--viewer-base)',
  focus: 'var(--pk-color-fixed-white)',
};
const searchStyle = {
  fontSize: 'clamp(var(--pk-text-heading-3-size), 5vw, var(--pk-text-heading-2-size))',
  fontWeight: 'var(--pk-font-weight-semibold)',
  lineHeight: 'var(--pk-leading-snug)',
  paddingBlock: 'var(--pk-space-2)',
};
const searchHint = '搜索中英文名或拼音';

export function ViewerDirectory({ token, onUnauthorized }: { token: string; onUnauthorized: () => void }) {
  const [input, setInput] = useState('');
  const [query, setQuery] = useState('');
  const [selection, setSelection] = useState<Person>();
  const [detail, setDetail] = useState<Person>();
  const [detailError, setDetailError] = useState('');
  const [dialog, setDialog] = useState<'details' | 'photo' | null>(null);
  const [readyOriginal, setReadyOriginal] = useState<string>();
  const [decodedOriginal, setDecodedOriginal] = useState<string>();
  const search = useRef<HTMLInputElement>(null);
  const hero = useRef<HTMLElement>(null);
  const end = useRef<HTMLDivElement>(null);
  const composing = useRef(false);

  const directory = useDirectory(query, token, onUnauthorized);
  const { busy, current, error, loadMore } = directory;
  const displayed = query && directory.result?.query ? directory.result : current;
  const active = query ? selection ?? displayed?.people[0] : undefined;
  const candidates = displayed?.people.filter(({ id }) => id !== active?.id) ?? [];
  const completion = input.trim() === query ? current?.prediction?.completion : undefined;
  const detailRecord = detail?.id === active?.id ? detail : undefined;
  const originalPath = active?.photo.url;
  const settled = Boolean(current || selection);
  const requestedOriginal = dialog === 'photo' || readyOriginal === originalPath ? originalPath : undefined;
  const photo = usePhotoUrls(
    [requestedOriginal, active?.photo.previewUrl, ...candidates.map((person) => person.photo.previewUrl)],
    token, onUnauthorized,
  );
  const original = photo(requestedOriginal);
  const previewSrc = photo(active?.photo.previewUrl)?.src ?? cover;
  const originalSrc = original?.src;
  const sharp = Boolean(originalSrc && decodedOriginal === originalSrc);

  useEffect(() => {
    if (!originalPath || !settled || originalPath === readyOriginal) return;
    const timer = window.setTimeout(() => setReadyOriginal(originalPath), 240);
    return () => window.clearTimeout(timer);
  }, [originalPath, settled, readyOriginal]);

  useEffect(() => {
    const id = active?.id;
    if (dialog !== 'details' || id == null) return;
    const controller = new AbortController();
    setDetailError('');
    void api<Person>('/api/people/' + id, { signal: controller.signal }, token).then((person) => {
      if (!controller.signal.aborted) setDetail(person);
    }, (failure: unknown) => {
      if (controller.signal.aborted) return;
      if (failure instanceof ApiError && failure.status === 401) onUnauthorized();
      else setDetailError(errorMessage(failure));
    });
    return () => controller.abort();
  }, [active?.id, dialog, token, onUnauthorized]);

  useEffect(() => {
    const target = end.current;
    if (!target || busy || error) return;

    const observer = new IntersectionObserver(([entry]) => {
      if (!entry.isIntersecting) return;
      observer.disconnect();
      loadMore();
    });
    observer.observe(target);
    return () => observer.disconnect();
  }, [busy, error, loadMore]);

  async function revealOriginal(image: HTMLImageElement) {
    const src = image.currentSrc;
    await image.decode().catch(() => undefined);
    if (image.isConnected && image.currentSrc === src && image.naturalWidth > 0) {
      setDecodedOriginal(src);
    }
  }

  function updateSearch(value: string) {
    setInput(value);
    if (composing.current || value.trim() === query) return;
    setQuery(value.trim());
    setSelection(undefined);
    directory.rewind();
  }

  function choose(person: Person | undefined, reveal = false) {
    if (!person) return;
    if (!query) updateSearch(person.name);
    setSelection(person);
    if (reveal) {
      hero.current?.focus({ preventScroll: true });
      hero.current?.scrollIntoView({ block: 'nearest', behavior: 'instant' });
    }
  }

  function acceptCompletion() {
    if (!completion) return;
    const top = current?.prediction?.matches[0];
    if (!top) return;
    updateSearch(top.matchedValue);
    setSelection(top.person);
    search.current?.focus();
  }

  function handleKeys(event: KeyboardEvent<HTMLInputElement>) {
    if (event.nativeEvent.isComposing || composing.current) return;
    const input = event.currentTarget;
    if (event.key === 'ArrowRight' && !event.altKey && !event.metaKey && !event.ctrlKey && !event.shiftKey &&
      input.selectionStart === input.value.length && input.selectionEnd === input.value.length && completion) {
      event.preventDefault();
      acceptCompletion();
    }
  }

  const theme = active?.photo.dominantColor;
  const style = theme && /^#[0-9a-f]{6}$/i.test(theme)
    ? { '--viewer-photo-color': theme } as CSSProperties
    : undefined;
  const matching = Boolean(query);
  const listTitle = matching ? '其他匹配的候选人' : '浏览人员';
  const hasPeople = Boolean(displayed?.people.length);
  const grade = active?.grade ?? '';
  const numericGrade = /^\d{1,3}$/.test(grade) ? Number(grade) : undefined;
  const caption = active
    ? [active.englishName, numericGrade == null ? '年级 ' + grade : '年级'].filter(Boolean).join(' · ')
    : '照片查询';

  return (
    <main className="viewer viewer-directory" style={style}>
      <AutoLayout as="section" withoutAnimation ref={hero} tabIndex={-1}
        aria-label={active ? active.name : 'PhotoViewer'} data-portrait={active ? '' : undefined}
        direction="vertical" width={{ fixed: '100%' }} horizontalAlignment="center" verticalAlignment="bottom"
        padding={{ horizontal: 'var(--viewer-inset)', bottom: 'var(--pk-space-8)' }}
        gap="var(--pk-space-5)" className="viewer-hero">
        <AutoLayout.Item absolute={{ top: 0, right: 0, bottom: 0, left: 0 }} className="viewer-hero-media">
          <div className="viewer-hero-images" data-image-state={active ? (sharp ? 'sharp' : 'preview') : 'backdrop'}>
            <img className="viewer-cover" src={previewSrc} alt="" decoding="async" />
            {originalSrc && <img key={originalSrc} className="viewer-cover viewer-cover-original"
              src={originalSrc} alt="" decoding="async" onLoad={(event) => void revealOriginal(event.currentTarget)} />}
          </div>
        </AutoLayout.Item>
        <AutoLayout withoutAnimation width="fill" maxWidth={760} direction="vertical" horizontalAlignment="center"
          gap="var(--pk-space-2)" className="viewer-hero-copy">
          <Heading level={1} color="white" className="viewer-title" wrap="balance">
            {active?.name ?? 'PhotoViewer'}
          </Heading>
          <Text color="secondary" variant="body-1-strong" className="viewer-subtitle">
            <MorphText text={caption} />
            {numericGrade != null && <>
              {' '}
              <AnimatedNumber value={numericGrade} continuous
                format={{ useGrouping: false, minimumIntegerDigits: grade.length }} />
            </>}
          </Text>
        </AutoLayout>
        <AutoLayout withoutAnimation height={{ fixed: 'var(--pk-control-2xl)' }} verticalAlignment="center"
          gap="var(--pk-space-4)" className="viewer-hero-copy viewer-hero-actions">
          {active && <>
            <IconButton size="lg" pill icon={InfoIcon} colors={heroColors} aria-label="人员资料"
              title="人员资料" onClick={() => setDialog('details')} />
            <IconButton variant="primary" depth size="2xl" pill icon={ImageIcon} colors={primaryColors} aria-label="查看原图"
              title="查看原图" onClick={() => setDialog('photo')} />
            <IconButton size="lg" pill icon={SearchIcon} colors={heroColors} aria-label="跳到姓名搜索"
              title="跳到姓名搜索" onClick={() => search.current?.focus()} />
          </>}
        </AutoLayout>
      </AutoLayout>

      <div className="viewer-content">
        <AutoLayout as="form" withoutAnimation role="search" aria-label="姓名搜索" direction="vertical"
          width={{ fixed: '100%' }} gap="var(--pk-space-2)" className="viewer-search" onSubmit={(event) => {
            event.preventDefault();
            if (!composing.current && query) choose(current?.people[0]);
          }}>
          <SearchInput ref={search} id="person-search" aria-label={searchHint}
            value={input} onChange={updateSearch} onKeyDown={handleKeys}
            placeholder={searchHint} autoComplete="off" maxLength={120} pill={false} shortcutHint=""
            onCompositionStart={() => { composing.current = true; }}
            onCompositionEnd={(event) => {
              composing.current = false;
              updateSearch(event.currentTarget.value);
            }}
            style={searchStyle}
            trailingAction={query ? <IconButton icon={ArrowRightIcon} aria-label="查看首个匹配"
              size="lg" pill variant="ghost" colors={heroColors} type="submit"
              loading={busy} disabled={busy || !current?.people.length} /> : undefined} />
          {completion && (
            <Button size="sm" variant="ghost" colors={rowColors} pill animateText={false}
              aria-label={'补全为 ' + current?.prediction?.matches[0]?.matchedValue}
              trailingVisual={ArrowRightIcon} onClick={acceptCompletion}>
              {'补全 ' + (completion.length > 14 ? completion.slice(0, 14) + '…' : completion)}
            </Button>
          )}
        </AutoLayout>

        <section aria-labelledby="candidate-heading" aria-busy={busy} className="viewer-candidates">
          <Heading level={2} id="candidate-heading" color="white" variant="heading-2-strong" className="viewer-list-title">
            {listTitle}
          </Heading>
          {error && <Banner tone="critical" title="无法读取名单" description={error}
            actionLabel="重试" onAction={directory.retry} />}

          <div className="viewer-results-viewport">
            <AutoLayout as="ul" direction="vertical" width={{ fixed: '100%' }} className="viewer-results"
              aria-label={listTitle} hidden={!candidates.length}>
              {candidates.map((person) => {
                const prediction = displayed?.prediction?.matches.find(({ person: match }) => match.id === person.id);
                const subtitle = [
                  person.englishName,
                  prediction?.matchedField === 'pinyin' ? prediction.matchedValue : undefined,
                  '年级 ' + person.grade,
                ].filter(Boolean).join(' · ');
                return (
                  <AutoLayout.Item as="li" key={person.id} width="fill" className="viewer-result">
                    <Button variant="ghost" size="2xl" fullWidth alignContent="between" colors={rowColors}
                      className="viewer-result-button"
                      disabled={!current} onClick={() => choose(person, true)} trailingAction={ChevronRightIcon}
                      leadingVisual={
                        <AutoLayout as="span" withoutAnimation padding="var(--pk-space-2)" className="viewer-result-thumbnail">
                          <Avatar src={photo(person.photo.previewUrl)?.src} alt="" fallback={Array.from(person.name)[0]}
                            shape="square" size="xl" bgColor={person.photo.dominantColor} textColor="var(--viewer-avatar-text)" />
                        </AutoLayout>
                      }>
                      <AutoLayout as="span" withoutAnimation direction="vertical" gap="var(--pk-space-0-5)"
                        className="viewer-result-copy">
                        <Text variant="body-1-strong" animate={false}>{person.name}</Text>
                        <Text color="secondary" variant="body-4-regular" animate={false}>{subtitle}</Text>
                      </AutoLayout>
                    </Button>
                  </AutoLayout.Item>
                );
              })}
            </AutoLayout>
          </div>

          {busy && (
            <AutoLayout withoutAnimation width={{ fixed: '100%' }} gap="var(--pk-space-2)"
              verticalAlignment="center" role="status">
              <Spinner size="sm" label={matching ? '正在查询' : '正在读取名单'} />
              <Text color="secondary" variant="body-4-regular" animate={false}>{matching ? '正在查询…' : '正在读取名单…'}</Text>
            </AutoLayout>
          )}
          {!busy && !error && candidates.length === 0 && (
            <EmptyState icon={matching ? SearchIcon : PersonIcon}
              title={hasPeople ? '没有其他候选人' : matching ? '未找到匹配的人员' : '暂无人员'}
              description={matching && !hasPeople ? '试试姓名中的其他字，或输入拼音。' : undefined} />
          )}
          {current?.nextOffset != null && <div ref={end} className="viewer-list-end" aria-hidden="true" />}
        </section>
      </div>

      <Modal open={dialog === 'details'} onClose={() => setDialog(null)} title="人员资料" size="sm">
        <AutoLayout withoutAnimation direction="vertical" width={{ fixed: '100%' }} gap="var(--pk-space-4)">
          {detailError ? <Banner tone="critical" title={detailError} /> : !detailRecord ? <Spinner label="正在读取人员资料" /> : (
            <AutoLayout as="dl" withoutAnimation direction="grid" width="fill" columns={['hug', 'fill']}
              gap="var(--pk-space-3)" className="viewer-details">
              {[
                ['姓名', detailRecord.name], ['英文名', detailRecord.englishName],
                ['年级', detailRecord.grade], ['性别', detailRecord.gender], ['出生日期', detailRecord.birthDate],
              ].filter(([, value]) => value).flatMap(([label, value]) => [
                <Text key={label + '-label'} as="dt" color="secondary">{label}</Text>,
                <Text key={label + '-value'} as="dd" variant="body-3-strong">{value}</Text>,
              ])}
            </AutoLayout>
          )}
        </AutoLayout>
      </Modal>
      <Modal open={dialog === 'photo'} onClose={() => setDialog(null)} title={active?.name ?? '原图'} size="xl">
        {original?.src ? <img className="viewer-original" src={original.src} alt={active?.name} decoding="async" />
          : original?.error ? <Banner tone="critical" title="无法读取原图" description={errorMessage(original.error)} />
          : <Spinner label="正在读取原图" />}
      </Modal>
    </main>
  );
}
