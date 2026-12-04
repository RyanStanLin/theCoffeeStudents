import { useCallback, useEffect, useState, useTransition } from 'react';
import { ApiError, errorMessage, peoplePage, predict, type Person, type Prediction } from './api';

const pageSize = 12;

interface DirectoryResult {
  query: string;
  people: Person[];
  prediction?: Prediction;
  nextOffset: number | null;
}

async function readDirectoryPage(query: string, offset: number, signal: AbortSignal, token: string) {
  if (query && offset === 0) {
    const prediction = await predict(query, pageSize + 1, signal, token);
    return {
      prediction,
      people: prediction.matches.slice(0, pageSize).map(({ person }) => person),
      nextOffset: prediction.matches.length > pageSize ? pageSize : null,
    };
  }
  const page = await peoplePage(query, pageSize, offset, signal, token);
  return { ...page, prediction: undefined };
}

export function useDirectory(query: string, token: string, onUnauthorized: () => void) {
  const [result, setResult] = useState<DirectoryResult>();
  const [pending, setPending] = useState({ query: '', offset: 0, revision: 0 });
  const [requesting, setRequesting] = useState(true);
  const [rendering, startTransition] = useTransition();
  const [error, setError] = useState('');
  const offset = pending.query === query ? pending.offset : 0;

  useEffect(() => {
    const controller = new AbortController();
    setRequesting(true);
    setError('');
    const timer = window.setTimeout(async () => {
      try {
        const page = await readDirectoryPage(query, offset, controller.signal, token);
        if (controller.signal.aborted) return;
        startTransition(() => setResult((previous) => ({
          ...page,
          query,
          people: offset && previous?.query === query
            ? [...previous.people, ...page.people.filter((person) => !previous.people.some(({ id }) => id === person.id))]
            : page.people,
          prediction: offset && previous?.query === query ? previous.prediction : page.prediction,
        })));
      } catch (failure) {
        if (controller.signal.aborted) return;
        if (failure instanceof ApiError && failure.status === 401) onUnauthorized();
        else setError(errorMessage(failure));
      } finally {
        if (!controller.signal.aborted) setRequesting(false);
      }
    }, query && offset === 0 ? 180 : 0);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, [query, offset, pending.revision, token, onUnauthorized, startTransition]);

  const current = result?.query === query ? result : undefined;
  const busy = requesting || rendering || (!current && !error);
  const nextOffset = current?.nextOffset;
  const loadMore = useCallback(() => {
    if (!busy && nextOffset != null) {
      setPending((previous) => ({ query, offset: nextOffset, revision: previous.revision }));
    }
  }, [busy, nextOffset, query]);

  return {
    result,
    current,
    busy,
    error,
    retry: () => setPending((previous) => ({ ...previous, revision: previous.revision + 1 })),
    loadMore,
    rewind: () => setPending((previous) => previous.offset ? { ...previous, query: '', offset: 0 } : previous),
  };
}
