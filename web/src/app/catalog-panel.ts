import { HttpClient } from '@angular/common/http';
import { Component, inject, OnInit, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { CatalogCategory } from './models';
import { categoryIcon, formatPrice } from './reply-text';

const GENDERS: Record<string, string> = { women: 'נשים', men: 'גברים', kids: 'ילדים', unisex: 'יוניסקס' };

/**
 * "What's in the store": every product by category, read from the catalog API (no LLM involved).
 * Lets someone who does not know the catalog see what to ask for, and start a question with one click.
 */
@Component({
  selector: 'app-catalog-panel',
  template: `
    <div class="backdrop" (click)="closed.emit()"></div>
    <aside role="dialog" aria-label="מה יש בחנות">
      <div class="head">
        <div>
          <h2>מה יש בחנות</h2>
          <small>כל המוצרים מהקטלוג, ישירות ממסד הנתונים. לחיצה על קטגוריה מכינה שאלה לעוזר.</small>
        </div>
        <button type="button" class="close" (click)="closed.emit()" aria-label="סגירה">✕</button>
      </div>

      @if (error()) {
        <p class="error">{{ error() }}</p>
      } @else if (!categories()) {
        <p class="muted">טוען את הקטלוג…</p>
      } @else {
        @for (c of categories(); track c.slug) {
          <section>
            <button type="button" class="cat" (click)="ask.emit('מה יש לכם ב' + c.name + '?')">
              <span class="icon" aria-hidden="true">{{ icon(c.slug) }}</span>
              <strong>{{ c.name }}</strong>
              <span class="muted">{{ c.product_count }} מוצרים · {{ price(c.min_price) }}–{{ price(c.max_price) }}</span>
            </button>
            <ul>
              @for (p of c.products; track p.product_id) {
                <li>
                  <div class="line">
                    <span class="name">{{ p.name }}</span>
                    <span class="price">
                      @if (p.original_price) {
                        <s>{{ price(p.original_price) }}</s>
                      }
                      <strong [class.sale]="p.on_sale">{{ price(p.price) }}</strong>
                    </span>
                  </div>
                  <div class="muted small">
                    {{ gender(p.gender) }} · {{ p.available_colors.join(', ') }} · מידות {{ p.available_sizes.join(', ') }}
                  </div>
                </li>
              }
            </ul>
          </section>
        }
      }
    </aside>
  `,
  styles: `
    .backdrop { position: fixed; inset: 0; background: #10182866; z-index: 10; }
    aside { position: fixed; inset-block: 0; inset-inline-end: 0; width: min(460px, 100%); background: var(--bg); z-index: 11;
      overflow-y: auto; padding: 16px 18px 24px; box-shadow: 0 0 30px #0003; }
    .head { display: flex; gap: 12px; align-items: flex-start; justify-content: space-between; margin-bottom: 12px; }
    h2 { margin: 0 0 2px; font-size: 20px; }
    .close { background: none; border: 0; font-size: 18px; cursor: pointer; padding: 4px 8px; color: var(--muted); }
    section { background: #fff; border: 1px solid var(--line); border-radius: 14px; margin-bottom: 10px; overflow: hidden; }
    .cat { display: flex; gap: 8px; align-items: baseline; flex-wrap: wrap; width: 100%; text-align: start; font: inherit;
      background: var(--soft); border: 0; padding: 10px 12px; cursor: pointer; }
    .cat:hover { background: #e4f8a8; }
    .icon { font-size: 18px; }
    ul { list-style: none; margin: 0; padding: 4px 12px 8px; }
    li { padding: 7px 0; border-bottom: 1px solid var(--line); }
    li:last-child { border-bottom: 0; }
    .line { display: flex; justify-content: space-between; gap: 10px; }
    .name { font-weight: 600; font-size: 14px; }
    .price { white-space: nowrap; font-size: 14px; display: flex; gap: 6px; align-items: baseline; }
    .price s, .price strong { unicode-bidi: isolate; }
    .price s { color: var(--muted); font-size: 12px; }
    .sale { color: #b23c00; }
    .muted { color: var(--muted); font-size: 13px; }
    .small { font-size: 12px; margin-top: 2px; }
    .error { color: #8a1f1f; }
  `,
})
export class CatalogPanel implements OnInit {
  readonly closed = output<void>();
  /** A question to put in the chat box, from clicking a category. */
  readonly ask = output<string>();

  protected readonly categories = signal<CatalogCategory[] | null>(null);
  protected readonly error = signal('');
  protected readonly price = formatPrice;
  protected readonly icon = categoryIcon;
  private readonly http = inject(HttpClient);

  async ngOnInit(): Promise<void> {
    try {
      const body = await firstValueFrom(this.http.get<{ categories: CatalogCategory[] }>('/api/catalog'));
      this.categories.set(body.categories);
    } catch {
      this.error.set('לא הצלחתי לטעון את הקטלוג. נסו שוב בעוד דקה.');
    }
  }

  protected gender(value: string): string {
    return GENDERS[value] ?? value;
  }
}
