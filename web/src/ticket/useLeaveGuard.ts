import { useEffect } from 'react';
import { useBlocker } from 'react-router';

const QUESTION = 'Your text has not been sent. Leave this page and lose it?';

/** Asks before the page is left with an unsent text: by a link or "back", and by closing or reloading the tab. */
export function useLeaveGuard(hasUnsentText: boolean) {
  const blocker = useBlocker(({ currentLocation, nextLocation }) =>
    hasUnsentText && currentLocation.pathname !== nextLocation.pathname);
  useEffect(() => {
    if (blocker.state === 'blocked') {
      if (window.confirm(QUESTION)) {
        blocker.proceed();
      } else {
        blocker.reset();
      }
    }
  }, [blocker]);

  useEffect(() => {
    if (!hasUnsentText) {
      return;
    }

    // The browser shows its own question.
    const ask = (event: BeforeUnloadEvent) => event.preventDefault();
    window.addEventListener('beforeunload', ask);
    return () => window.removeEventListener('beforeunload', ask);
  }, [hasUnsentText]);
}
