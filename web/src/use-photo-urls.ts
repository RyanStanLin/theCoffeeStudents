import { startTransition, useEffect, useMemo, useRef, useState } from 'react';
import { ApiError, readPhoto } from './api';

interface LoadedPhoto {
  src?: string;
  error?: unknown;
}

export function usePhotoUrls(paths: Array<string | undefined>, token: string, onUnauthorized: () => void) {
  const key = [...new Set(paths.filter(Boolean))].sort().join('\n');
  const registry = useMemo(() => new Map<string, {
    controller: AbortController;
    photo?: LoadedPhoto;
  }>(), [token]);
  const retiring = useMemo(() => new Map<string, number>(), [token]);
  const paint = useRef<number | null>(null);
  const [, render] = useState(0);

  useEffect(() => () => {
    if (paint.current !== null) {
      window.cancelAnimationFrame(paint.current);
      paint.current = null;
    }
    for (const entry of registry.values()) {
      entry.controller.abort();
      if (entry.photo?.src) URL.revokeObjectURL(entry.photo.src);
    }
    registry.clear();
    for (const [src, timeout] of retiring) {
      window.clearTimeout(timeout);
      URL.revokeObjectURL(src);
    }
    retiring.clear();
  }, [registry, retiring]);

  useEffect(() => {
    function notify() {
      if (paint.current !== null) return;
      paint.current = window.requestAnimationFrame(() => {
        paint.current = null;
        startTransition(() => render((version) => version + 1));
      });
    }

    const wanted = new Set(key ? key.split('\n') : []);
    for (const [path, entry] of registry) {
      if (wanted.has(path)) continue;
      entry.controller.abort();
      const src = entry.photo?.src;
      if (src) {
        // AutoLayout keeps the old image alive in its exiting layer.
        const duration = getComputedStyle(document.documentElement).getPropertyValue('--pk-duration-morph').trim();
        const milliseconds = Number.parseFloat(duration) * (duration.endsWith('ms') ? 1 : 1000);
        retiring.set(src, window.setTimeout(() => {
          URL.revokeObjectURL(src);
          retiring.delete(src);
        }, Math.ceil(milliseconds || 380) + 100));
      }
      registry.delete(path);
    }
    for (const path of wanted) {
      if (registry.has(path)) continue;
      const controller = new AbortController();
      const entry: NonNullable<ReturnType<typeof registry.get>> = { controller };
      registry.set(path, entry);

      void readPhoto(path, controller.signal, token).then((blob) => {
        if (controller.signal.aborted) return;
        entry.photo = { src: URL.createObjectURL(blob) };
        notify();
      }, (error: unknown) => {
        if (controller.signal.aborted) return;
        if (error instanceof ApiError && error.status === 401) onUnauthorized();
        entry.photo = { error };
        notify();
      });
    }
  }, [key, token, registry, retiring, onUnauthorized]);

  return (path: string | undefined) => path ? registry.get(path)?.photo : undefined;
}
