export function parsePlaceId(raw: string): number {
  const trimmed = raw.trim();
  const match = trimmed.match(/(?:games|places)\/(\d+)/i) ?? trimmed.match(/placeId=(\d+)/i);
  const id = Number(/^\d+$/.test(trimmed) ? trimmed : match?.[1]);
  return Number.isSafeInteger(id) && id > 0 ? id : 0;
}
