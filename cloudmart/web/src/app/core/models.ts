export interface User {
  id: string;
  email: string;
  displayName: string;
  role: string;
  createdAt: string;
}

export interface AuthResponse {
  accessToken: string;
  tokenType: string;
  expiresAt: string;
  user: User;
}

export interface LoginRequest {
  email: string;
  password: string;
}

export interface RegisterRequest {
  email: string;
  password: string;
  displayName: string;
}

export interface Product {
  id: string;
  sku: string;
  name: string;
  description: string;
  category: string;
  brand: string;
  price: number;
  stock: number;
  rating: number;
  tags: string[];
  isActive: boolean;
  createdAt: string;
}

export interface ProductPage {
  items: Product[];
  total: number;
  page: number;
  pageSize: number;
  mode: string;
  tookMs: number;
  indexHint: string;
}

export interface CategoryCount {
  category: string;
  count: number;
}

export interface ProductQuery {
  search?: string;
  category?: string;
  minPrice?: number;
  maxPrice?: number;
  sort?: string;
  page?: number;
  pageSize?: number;
  mode?: string;
}

export interface QueryExplainResult {
  mode: string;
  executionTimeMillis: number;
  totalDocsExamined: number;
  totalKeysExamined: number;
  nReturned: number;
  planStages: string[];
  rawExplain: string;
}

export interface Order {
  id: string;
  userId: string;
  userEmail: string;
  productId: string;
  productName: string;
  quantity: number;
  unitPrice: number;
  totalAmount: number;
  status: string;
  paymentId: string;
  createdAt: string;
  traceId: string | null;
}

export interface OrderPage {
  items: Order[];
  total: number;
  page: number;
  pageSize: number;
}

export interface OrderStats {
  totalOrders: number;
  ordersToday: number;
  pendingOutbox: number;
  revenue: number;
}

export interface Notification {
  id: string;
  orderId: string;
  title: string;
  message: string;
  createdAt: string;
  readAt: string | null;
}

export interface NotificationPage {
  items: Notification[];
  total: number;
  unread: number;
  page: number;
  pageSize: number;
}

export type ChaosPreset =
  | 'off'
  | 'latency-2s'
  | 'latency-5s'
  | 'errors-100'
  | 'flaky-30'
  | 'fail-next-5';

export interface ChaosRequest {
  latencyMs?: number;
  errorRatePercent?: number;
  failNext?: number;
  durationSeconds?: number;
  preset?: ChaosPreset;
  reset?: boolean;
}

export interface ChaosSnapshot {
  latencyMs: number;
  errorRatePercent: number;
  failNext: number;
  injectedCount: number;
  preset: string | null;
  updatedAt: string;
  resetAt: string | null;
}

export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  traceId?: string;
  chaosType?: string;
  errors?: Record<string, string[]>;
}
