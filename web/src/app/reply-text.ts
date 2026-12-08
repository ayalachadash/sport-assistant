/**
 * The model marks products as [#12]. The marker is for the code (which card to show), not for the customer,
 * so it is removed from the text; the cards appear under the message in the same order.
 */
export function replyText(reply: string): string {
  return reply
    .replace(/\s*\[#\d+\]/g, '')
    .replace(/\*\*(.+?)\*\*/g, '$1')
    .replace(/[ \t]+\n/g, '\n')
    .trim();
}

const CATEGORY_ICONS: Record<string, string> = {
  'running-shoes': '👟',
  'training-shoes': '👟',
  'basketball-shoes': '🏀',
  'lifestyle-shoes': '👟',
  tops: '👕',
  'sports-bras': '🎽',
  shorts: '🩳',
  leggings: '🧘',
  outerwear: '🧥',
  socks: '🧦',
  accessories: '🎒',
};

export function categoryIcon(category: string): string {
  return CATEGORY_ICONS[category] ?? '🛍️';
}

export function formatPrice(value: number): string {
  return `${value.toFixed(2)} ₪`;
}
