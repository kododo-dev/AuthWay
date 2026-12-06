import { createContext, useContext, useEffect, useState, type ReactNode } from 'react';
import { useShell } from '../components/shell';
import { getCapabilities, type Capabilities } from '../api/api';

const CapabilitiesContext = createContext<Capabilities | null>(null);

/** What the application's Identity supports, loaded once; the views wait for it. */
export function CapabilitiesProvider({ children }: { children: (failed: boolean) => ReactNode }) {
  const { api } = useShell();
  const [capabilities, setCapabilities] = useState<Capabilities | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    getCapabilities(api).then(setCapabilities, () => setFailed(true));
  }, [api]);

  if (failed) return <>{children(true)}</>;
  if (!capabilities) return null;
  return <CapabilitiesContext.Provider value={capabilities}>{children(false)}</CapabilitiesContext.Provider>;
}

export const useCapabilities = () => useContext(CapabilitiesContext);
