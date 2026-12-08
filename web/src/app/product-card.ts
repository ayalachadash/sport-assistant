import { Component, computed, input } from '@angular/core';
import { Product } from './models';
import { categoryIcon, formatPrice } from './reply-text';

@Component({
  selector: 'app-product-card',
  template: `
    @let p = product();
    <article class="card">
      <div class="art" aria-hidden="true">{{ icon() }}</div>
      <div class="body">
        <div class="top">
          <span class="brand">{{ p.brand }}</span>
          @if (p.on_sale) {
            <span class="badge sale">מבצע</span>
          }
          @if (p.low_stock) {
            <span class="badge low">כמעט אזל</span>
          }
        </div>
        <h3>{{ p.name }}</h3>
        <div class="price">
          <strong>{{ price(p.price) }}</strong>
          @if (p.original_price) {
            <s>{{ price(p.original_price) }}</s>
          }
        </div>
        @if (p.matching_variants?.length) {
          <p class="meta">זמין: {{ p.matching_variants!.join(' · ') }}</p>
        } @else {
          <p class="meta">צבעים: {{ p.available_colors.join(', ') }}</p>
          <p class="meta">מידות: {{ p.available_sizes.join(', ') }}</p>
        }
        <p class="sku">{{ p.category_name }} · מק"ט {{ p.sku }}</p>
      </div>
    </article>
  `,
  styles: `
    .card { display: flex; gap: 12px; background: #fff; border: 1px solid var(--line); border-radius: 14px; padding: 12px; min-width: 0; }
    .art { flex: none; width: 64px; height: 64px; border-radius: 12px; background: var(--soft); display: grid; place-items: center; font-size: 32px; }
    .body { min-width: 0; flex: 1; }
    .top { display: flex; gap: 6px; align-items: center; flex-wrap: wrap; }
    .brand { font-size: 12px; font-weight: 700; color: var(--muted); letter-spacing: .04em; text-transform: uppercase; }
    .badge { font-size: 11px; font-weight: 700; padding: 1px 8px; border-radius: 99px; }
    .sale { background: #ffe8dc; color: #b23c00; }
    .low { background: #fff4c2; color: #7a5b00; }
    h3 { margin: 2px 0 4px; font-size: 15px; font-weight: 700; }
    .price { display: flex; gap: 8px; align-items: baseline; }
    .price strong { font-size: 17px; color: var(--ink); }
    .price s { color: var(--muted); font-size: 13px; }
    .meta { margin: 4px 0 0; font-size: 13px; color: #333; }
    .sku { margin: 4px 0 0; font-size: 11px; color: var(--muted); }
  `,
})
export class ProductCard {
  readonly product = input.required<Product>();
  readonly icon = computed(() => categoryIcon(this.product().category));
  protected readonly price = formatPrice;
}
