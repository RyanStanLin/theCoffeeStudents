import { useRef, useState } from 'react';
import { ApiError, errorMessage } from './api';

export function useMutation(onUnauthorized?: () => void) {
  const running = useRef(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  async function perform(action: () => Promise<void>) {
    if (running.current) return;
    running.current = true;
    setBusy(true);
    setError('');
    try {
      await action();
    } catch (failure) {
      if (onUnauthorized && failure instanceof ApiError && failure.status === 401) onUnauthorized();
      setError(errorMessage(failure));
    } finally {
      running.current = false;
      setBusy(false);
    }
  }

  return { busy, error, clearError: () => setError(''), perform };
}
