import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { App } from './app';
import { ChatService } from './chat.service';
import { ChatResponse } from './models';
import { replyText } from './reply-text';

const RESPONSE: ChatResponse = {
  reply: 'מצאתי: Velox Breeze לנשים [#1] ב-279.90 ₪.',
  products: [
    {
      product_id: 1, sku: 'RUN-W-101', name: 'Velox Breeze לנשים', brand: 'Velox', category: 'running-shoes',
      category_name: 'נעלי ריצה', gender: 'women', price: 279.9, on_sale: false,
      available_colors: ['לבן'], available_sizes: ['38'], matching_variants: ['לבן / 38'], low_stock: true,
    },
  ],
  tool_calls: [{ name: 'search_products', arguments: { size: '38' }, ok: true }],
  grounding: 'ok',
};

describe('App', () => {
  let http: HttpTestingController;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    }).compileComponents();
    http = TestBed.inject(HttpTestingController);
  });

  it('shows example questions before the first message', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('h1')?.textContent).toContain('מה מחפשים היום');
    expect(el.querySelectorAll('.examples button').length).toBe(4);
  });

  it('sends the whole conversation and shows cards built from the tool data', async () => {
    const fixture = TestBed.createComponent(App);
    const chat = TestBed.inject(ChatService);

    const sent = chat.send('נעלי ריצה במידה 38');
    const request = http.expectOne('/api/chat');
    expect(request.request.body).toEqual({ messages: [{ role: 'user', content: 'נעלי ריצה במידה 38' }] });
    request.flush(RESPONSE);
    await sent;
    fixture.detectChanges();
    await fixture.whenStable();

    const el = fixture.nativeElement as HTMLElement;
    const bubbles = [...el.querySelectorAll('.bubble')].map((b) => b.textContent?.trim());
    expect(bubbles[1]).toBe('מצאתי: Velox Breeze לנשים ב-279.90 ₪.');
    const card = el.querySelector('app-product-card')!;
    expect(card.textContent).toContain('279.90 ₪');
    expect(card.textContent).toContain('לבן / 38');
    expect(card.textContent).toContain('כמעט אזל');
  });

  it('shows the server error message when the assistant is unavailable', async () => {
    const chat = TestBed.inject(ChatService);
    const sent = chat.send('היי');
    http.expectOne('/api/chat').flush({ detail: 'העוזר לא זמין כרגע.' }, { status: 503, statusText: 'Unavailable' });
    await sent;
    const last = chat.messages().at(-1)!;
    expect(last.error).toBe(true);
    expect(last.content).toBe('העוזר לא זמין כרגע.');
  });

  it('does not resend failed messages as history', async () => {
    const chat = TestBed.inject(ChatService);
    const first = chat.send('היי');
    http.expectOne('/api/chat').flush({}, { status: 500, statusText: 'Error' });
    await first;
    const second = chat.send('נעלי ריצה');
    const request = http.expectOne('/api/chat');
    expect(request.request.body.messages.map((m: { role: string }) => m.role)).toEqual(['user', 'user']);
    request.flush(RESPONSE);
    await second;
  });
  it('lists the catalog from /api/catalog and turns a category click into a question', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    (el.querySelector('header .ghost') as HTMLButtonElement).click();
    fixture.detectChanges();

    http.expectOne('/api/catalog').flush({
      categories: [{ slug: 'running-shoes', name: 'נעלי ריצה', product_count: 1, min_price: 279.9, max_price: 279.9,
        genders: ['women'], brands: ['Velox'], products: RESPONSE.products }],
    });
    await fixture.whenStable();
    fixture.detectChanges();
    expect(el.querySelector('app-catalog-panel li')?.textContent).toContain('Velox Breeze לנשים');
    expect(el.querySelector('app-catalog-panel li')?.textContent).toContain('279.90 ₪');

    (el.querySelector('app-catalog-panel .cat') as HTMLButtonElement).click();
    fixture.detectChanges();
    await fixture.whenStable();
    expect(el.querySelector('app-catalog-panel')).toBeNull();
    expect((el.querySelector('input[name=q]') as HTMLInputElement).value).toBe('מה יש לכם בנעלי ריצה?');
    http.expectNone('/api/chat');
  });
});

describe('replyText', () => {
  it('removes product markers and bold markdown', () => {
    expect(replyText('**Velox** [#1] ו-Kanga [#12].')).toBe('Velox ו-Kanga.');
  });
});
