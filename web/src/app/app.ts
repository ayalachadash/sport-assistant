import { JsonPipe } from '@angular/common';
import { Component, ElementRef, effect, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ChatService } from './chat.service';
import { ProductCard } from './product-card';
import { replyText } from './reply-text';

@Component({
  selector: 'app-root',
  imports: [FormsModule, JsonPipe, ProductCard],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  protected readonly chat = inject(ChatService);
  protected readonly draft = signal('');
  protected readonly text = replyText;
  protected readonly examples = [
    'אני מחפשת נעלי ספורט לבנות במידה 38 עד 300 ש"ח',
    'נעלי ריצה לגבר במידה 44',
    'טייץ שחור לנשים במידה M',
    'נעלי כדורסל במידה 38 עד 300',
  ];

  private readonly log = viewChild<ElementRef<HTMLElement>>('log');

  constructor() {
    // Keep the newest message in view.
    effect(() => {
      this.chat.messages();
      this.chat.busy();
      queueMicrotask(() => {
        const el = this.log()?.nativeElement;
        if (el) el.scrollTop = el.scrollHeight;
      });
    });
  }

  protected async submit(text = this.draft()): Promise<void> {
    if (!text.trim() || this.chat.busy()) return;
    this.draft.set('');
    await this.chat.send(text);
  }
}
