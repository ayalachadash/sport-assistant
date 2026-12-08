/** A product card, exactly as the tools API returned it. The UI never takes prices from the model's text. */
export interface Product {
  product_id: number;
  sku: string;
  name: string;
  brand: string;
  category: string;
  category_name: string;
  gender: string;
  price: number;
  original_price?: number | null;
  on_sale: boolean;
  available_colors: string[];
  available_sizes: string[];
  matching_variants?: string[] | null;
  low_stock: boolean;
}

export interface ToolCall {
  name: string;
  arguments: Record<string, unknown>;
  ok: boolean;
  error?: string | null;
}

export interface ChatResponse {
  reply: string;
  products: Product[];
  tool_calls: ToolCall[];
  grounding: 'ok' | 'repaired' | 'fallback';
}

export interface ChatMessage {
  role: 'user' | 'assistant';
  content: string;
  products?: Product[];
  toolCalls?: ToolCall[];
  grounding?: ChatResponse['grounding'];
  error?: boolean;
}

/** One category of the store, with its products, as GET /api/catalog returns it. */
export interface CatalogCategory {
  slug: string;
  name: string;
  product_count: number;
  min_price: number;
  max_price: number;
  genders: string[];
  brands: string[];
  products: Product[];
}
