import type { MouseEvent, ReactNode } from 'react';
import Link from '@mui/material/Link';
import type { SxProps, Theme } from '@mui/material/styles';
import { useShell } from './shell';

/** A link to a page of the panel that can also be opened in a new tab. */
export default function PageLink({ path, sx, children }: { path: string; sx?: SxProps<Theme>; children: ReactNode }) {
  const { navigate, href, wayId } = useShell();
  return (
    <Link
      href={href(wayId, path) ?? undefined}
      onClick={(e: MouseEvent) => {
        if (e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
        e.preventDefault();
        navigate(wayId, path);
      }}
      sx={sx}
    >
      {children}
    </Link>
  );
}
