import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ChatMessage, ChatResponse } from './models';

/**
 * Holds the conversation. The browser keeps the history and sends it with each question,
 * so the backend stays stateless and any server instance can answer.
 */
@Injectable({ providedIn: 'root' })
export class ChatService {
  private readonly http = inject(HttpClient);

  readonly messages = signal<ChatMessage[]>([]);
  readonly busy = signal(false);

  async send(text: string): Promise<void> {
    const question = text.trim();
    if (!question || this.busy()) return;

    this.messages.update((m) => [...m, { role: 'user', content: question }]);
    this.busy.set(true);
    try {
      const history = this.messages()
        .filter((m) => !m.error)
        .map((m) => ({ role: m.role, content: m.content }));
      const response = await firstValueFrom(this.http.post<ChatResponse>('/api/chat', { messages: history }));
      this.messages.update((m) => [
        ...m,
        {
          role: 'assistant',
          content: response.reply,
          products: response.products,
          toolCalls: response.tool_calls,
          grounding: response.grounding,
        },
      ]);
    } catch (e) {
      this.messages.update((m) => [...m, { role: 'assistant', content: errorText(e), error: true }]);
    } finally {
      this.busy.set(false);
    }
  }

  reset(): void {
    this.messages.set([]);
  }
}

function errorText(e: unknown): string {
  if (e instanceof HttpErrorResponse && typeof e.error?.detail === 'string') return e.error.detail;
  return 'משהו השתבש בחיבור לשרת. נסו שוב.';
}
