import { useEffect, useState } from 'react';

/** The current time, updated twice a minute, so "5 min left" does not become wrong on an open page. */
export function useNow(): number {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 30_000);
    return () => clearInterval(timer);
  }, []);
  return now;
}
