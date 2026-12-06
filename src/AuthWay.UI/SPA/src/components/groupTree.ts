import type { GroupSummary } from '../api/api';

export interface GroupNode {
  group: GroupSummary;
  depth: number;
}

/** The groups in the order of the tree, each followed by those below it. */
export function flatten(groups: GroupSummary[], parentId: string | null = null, depth = 0): GroupNode[] {
  return groups
    .filter(g => g.parentId === parentId)
    .flatMap(group => [{ group, depth }, ...flatten(groups, group.id, depth + 1)]);
}

/** The group and everything below it. */
export function subtreeIds(groups: GroupSummary[], id: string): Set<string> {
  return new Set([id, ...groups.filter(g => g.parentId === id).flatMap(g => [...subtreeIds(groups, g.id)])]);
}

/** The groups above, from the top of the tree. */
export function ancestors(groups: GroupSummary[], id: string): GroupSummary[] {
  const group = groups.find(g => g.id === id);
  if (!group?.parentId) return [];
  const parent = groups.find(g => g.id === group.parentId);
  return parent ? [...ancestors(groups, parent.id), parent] : [];
}

/** The names from the top of the tree, e.g. "Finance > Gdańsk". */
export function pathOf(groups: GroupSummary[], id: string): string {
  return [...ancestors(groups, id), ...groups.filter(g => g.id === id)].map(g => g.name).join(' > ');
}
