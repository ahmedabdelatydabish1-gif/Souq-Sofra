export interface Category {
  categoryId: number;
  nameAr: string;
  nameEn: string;
  slug: string;
  iconUrl?: string;
  imageUrl?: string;
  displayOrder: number;
  isActive?: boolean;
}

export interface CategoryCreate {
  nameAr: string;
  nameEn: string;
  slug?: string;
  iconUrl?: string;
  imageUrl?: string;
  displayOrder: number;
  isActive: boolean;
}

export interface ProductAddon {
  addonId?: number;
  nameAr: string;
  nameEn: string;
  price: number;
  catalogTemplateId?: number;
}

export interface AddonTemplate {
  addonTemplateId: number;
  nameAr: string;
  nameEn: string;
  price: number;
  isAvailable: boolean;
  scopeType: 'All' | 'Category' | 'Product';
  categoryId?: number;
  productId?: number;
}

export interface AddonTemplateCreate {
  nameAr: string;
  nameEn: string;
  price: number;
  isAvailable: boolean;
  scopeType: 'All' | 'Category' | 'Product';
  categoryId?: number;
  productId?: number;
}

export interface ProductVariant {
  variantId?: number;
  nameAr: string;
  nameEn: string;
  price: number;
  isDefault: boolean;
}

export interface Product {
  productId: number;
  categoryId: number;
  nameAr: string;
  nameEn: string;
  descriptionAr?: string;
  descriptionEn?: string;
  basePrice: number;
  discountPrice?: number;
  imageUrl?: string;
  isAvailable: boolean;
  isFeatured: boolean;
  isManuallyBestSelling?: boolean;
  completedSalesQuantity?: number;
  variants: ProductVariant[];
  addons: ProductAddon[];
  averageRating?: number;
  reviewCount?: number;
}

export interface ProductCreate {
  categoryId: number;
  nameAr: string;
  nameEn: string;
  descriptionAr?: string;
  descriptionEn?: string;
  basePrice: number;
  discountPrice?: number;
  imageUrl?: string;
  isAvailable: boolean;
  isFeatured: boolean;
  isManuallyBestSelling?: boolean;
  variants?: ProductVariant[];
  addons?: ProductAddon[];
  catalogAddonIds?: number[];
}

export interface CartItem {
  product: Product;
  selectedVariant?: ProductVariant;
  selectedAddons: ProductAddon[];
  quantity: number;
  unitPrice: number;
  totalPrice: number;
  specialInstructions?: string;
}

export interface OrderItemCreate {
  productId: number;
  variantId?: number;
  quantity: number;
  unitPrice: number;
  addonIds?: number[];
}

export interface DeliveryZone {
  id: string;
  emirate: string;
  emirateEn?: string;
  name: string;
  nameEn?: string;
  fee: number;
  enabled: boolean;
}

export interface OrderCreate {
  customerName: string;
  customerPhone: string;
  customerEmail?: string;
  deliveryAddress: string;
  branchId: number;
  deliveryType: 'delivery' | 'pickup';
  deliveryZoneId?: string;
  deliveryLatitude?: number;
  deliveryLongitude?: number;
  paymentMethod: string;
  notes?: string;
  items: OrderItemCreate[];
  orderChannel?: 'Website' | 'WhatsApp';
}

export interface OrderItemAddon {
  addonId: number;
  nameAr: string;
  nameEn: string;
  price: number;
}

export interface OrderItem {
  orderItemId: number;
  productId: number;
  variantId?: number;
  productNameAr: string;
  productNameEn: string;
  variantNameAr?: string;
  variantNameEn?: string;
  unitPrice: number;
  quantity: number;
  totalPrice: number;
  addons?: OrderItemAddon[];
  specialInstructions?: string;
}

export interface AdminOrder {
  orderId: number;
  orderNumber: string;
  customerName: string;
  customerPhone: string;
  customerEmail?: string;
  deliveryAddress: string;
  branchId: number;
  subTotal: number;
  deliveryFee: number;
  totalAmount: number;
  paymentMethod: string;
  orderStatus: 'Pending' | 'Preparing' | 'OutForDelivery' | 'Completed' | string;
  notes?: string;
  createdAt: string;
  items: OrderItem[];
  orderChannel: 'Website' | 'WhatsApp' | string;
  paymentStatus?: 'Pending' | 'AwaitingPayment' | 'Paid' | 'Failed' | 'Expired' | 'Cancelled' | 'PartiallyRefunded' | 'Refunded' | string;
  amountPaid?: number;
  amountRefunded?: number;
  paymentExpiresAt?: string | null;
  cashCollectionPoint?: 'Branch' | 'Driver' | string | null;
  paymentReference?: string | null;
}

export interface Branch {
  branchId: number;
  nameAr: string;
  nameEn: string;
  addressAr: string;
  addressEn: string;
  phone: string;
  whatsApp: string;
  latitude?: number;
  longitude?: number;
  isActive: boolean;
}

export interface SiteSettings {
  Announcement?: string;
  AnnouncementEn?: string;
  PhoneNumber?: string;
  WhatsApp?: string;
  DeliveryFee?: string;
  DeliveryZones?: string;
  MinOrderAmount?: string;
  WorkingHours?: string;
  VATPercentage?: string;
  LegalBusinessName?: string;
  LegalBusinessNameEn?: string;
  TradeLicenseNumber?: string;
  VatTrn?: string;
  SupportEmail?: string;
  SupportPhone?: string;
  PoliciesLastUpdated?: string;
  [key: string]: string | undefined;
}

export interface LoginResponse {
  token: string;
  fullName: string;
  email: string;
  role: string;
  expiresAt: string;
  permissions?: string[];
}

export interface PermissionDefinition {
  key: string;
  group: string;
  groupEn: string;
  label: string;
  labelEn: string;
}

export interface StaffUser {
  userId: number;
  fullName: string;
  email: string;
  phoneNumber?: string;
  role: 'User' | 'Admin' | 'SuperAdmin' | string;
  isActive: boolean;
  createdAt: string;
  permissions: string[];
}

export interface UserProfile {
  userId: number;
  fullName: string;
  email: string;
  phoneNumber?: string;
  role: string;
}

export interface RestaurantReview {
  reviewId: number;
  customerName: string;
  rating: number;
  comment: string;
  avatarUrl?: string;
  videoUrl?: string;
  createdAt: string;
}

export interface ProductReview {
  productReviewId: number;
  productId: number;
  customerName: string;
  rating: number;
  comment?: string;
  createdAt: string;
}

export interface ProductReviewCreate {
  productId: number;
  customerName: string;
  rating: number;
  comment?: string;
  phoneNumber?: string;
}

export interface AdminReview {
  type: 'restaurant' | 'product';
  id: number;
  productId?: number;
  productName?: string;
  customerName: string;
  phoneNumber?: string;
  rating: number;
  comment: string;
  avatarUrl?: string;
  videoUrl?: string;
  isApproved: boolean;
  createdAt: string;
}

export interface AdminReviewCreate {
  type: 'restaurant' | 'product';
  productId?: number;
  customerName: string;
  phoneNumber?: string;
  rating: number;
  comment: string;
  avatarUrl?: string;
  videoUrl?: string;
  isApproved: boolean;
}

export interface ProductReviewsSummary {
  productId: number;
  averageRating: number;
  totalReviews: number;
  reviews: ProductReview[];
}

export type PaymentMethod = 'Card' | 'Cash' | 'WhatsApp';
export type PaymentStatus = 'Pending' | 'AwaitingPayment' | 'Paid' | 'Failed' | 'Expired' | 'Cancelled' | 'PartiallyRefunded' | 'Refunded';

/** Public order status (GET /api/orders/{id}/track?token=). */
export interface OrderTracking {
  orderId: number;
  orderNumber: string;
  createdAt: string;
  orderStatus: string;
  paymentMethod: PaymentMethod;
  paymentStatus: PaymentStatus;
  paymentExpiresAt?: string | null;
  cashCollectionPoint?: 'Branch' | 'Driver' | null;
  deliveryType?: 'delivery' | 'pickup' | null;
  whatsAppConfirmedAt?: string | null;
  deliveryAddress: string;
  subTotal: number;
  deliveryFee: number;
  vatAmount: number;
  totalAmount: number;
  amountPaid: number;
  amountRefunded: number;
  items: { productNameAr: string; productNameEn: string; variantNameAr?: string; variantNameEn?: string; quantity: number; totalPrice: number; addons: { nameAr: string; nameEn: string; price: number }[] }[];
  paymentTimeline: { status: PaymentStatus; at: string }[];
  serverTime: string;
}

// ── Customer accounts ─────────────────────────────────────────────
export type CustomerAuthProvider = 'google' | 'email_password' | 'phone_otp';

export interface CustomerProfile {
  customerId: number;
  fullName: string;
  email?: string | null;
  phoneNumber?: string | null;
  avatarUrl?: string | null;
  providers: CustomerAuthProvider[];
}

export interface CustomerAuthProviders {
  providers: CustomerAuthProvider[];
  googleClientId?: string | null;
}

export type CustomerOrderStatus = 'Pending' | 'Preparing' | 'OutForDelivery' | 'Completed' | 'Cancelled';

/** What the customer may do with an order now (computed by the API). */
export interface CustomerOrderActions {
  needsConfirmation: boolean;
  paymentProblem: boolean;
  canCancel: boolean;
  canRetryPayment: boolean;
  canChangePaymentMethod: boolean;
}

export interface CustomerOrderSummary {
  orderId: number;
  orderNumber: string;
  createdAt: string;
  orderStatus: CustomerOrderStatus;
  paymentMethod: PaymentMethod;
  paymentStatus: PaymentStatus;
  deliveryType?: 'delivery' | 'pickup' | null;
  totalAmount: number;
  itemCount: number;
  items: { productNameAr: string; productNameEn: string; quantity: number }[];
  isActive: boolean;
  canReorder: boolean;
  actions: CustomerOrderActions;
}

export interface CustomerOrderPage { total: number; page: number; pageSize: number; items: CustomerOrderSummary[]; }

export interface CustomerOrderDetail {
  actions: CustomerOrderActions;
  alternativePaymentMethods: PaymentMethod[];
  whatsAppConfirmedAt?: string | null;
  cashCollectionPoint?: 'Branch' | 'Driver' | null;
  orderId: number;
  orderNumber: string;
  createdAt: string;
  orderStatus: CustomerOrderStatus;
  isActive: boolean;
  canReorder: boolean;
  deliveryType?: 'delivery' | 'pickup' | null;
  deliveryAddress: string;
  customerName: string;
  customerPhone: string;
  customerEmail?: string | null;
  notes?: string | null;
  paymentMethod: PaymentMethod;
  paymentStatus: PaymentStatus;
  subTotal: number;
  deliveryFee: number;
  vatAmount: number;
  totalAmount: number;
  amountPaid: number;
  amountRefunded: number;
  hasReceipt: boolean;
  viewToken: string;
  steps: CustomerOrderStatus[];
  timeline: { status: CustomerOrderStatus; at: string }[];
  items: { productId: number; productNameAr: string; productNameEn: string; variantNameAr?: string; variantNameEn?: string; unitPrice: number; quantity: number; totalPrice: number; addons: { nameAr: string; nameEn: string; price: number }[] }[];
}

export type ReorderItemStatus = 'ok' | 'price_changed' | 'options_changed' | 'unavailable';

export interface ReorderPreviewItem {
  orderItemId: number;
  productId: number;
  variantId?: number | null;
  nameAr: string;
  nameEn: string;
  variantNameAr?: string | null;
  variantNameEn?: string | null;
  imageUrl?: string | null;
  quantity: number;
  status: ReorderItemStatus;
  reason?: 'product_unavailable' | 'variant_unavailable' | 'addon_unavailable' | null;
  originalUnitPrice: number;
  currentUnitPrice?: number | null;
  currentLineTotal?: number | null;
  addons: { addonId: number; nameAr: string; nameEn: string; originalPrice: number; currentPrice?: number | null; available: boolean }[];
  availableAddonIds: number[];
}

export interface ReorderPreview {
  sourceOrderId: number;
  sourceOrderNumber: string;
  items: ReorderPreviewItem[];
  contact: { name: string; phone: string; email?: string | null };
  delivery: {
    type: 'delivery' | 'pickup';
    zoneId?: string | null;
    zoneAvailable: boolean;
    zoneEmirate?: string | null;
    zoneName?: string | null;
    latitude?: number | null;
    longitude?: number | null;
    addressDetails?: string | null;
    displayAddress: string;
    originalFee: number;
    currentFee: number;
    ready: boolean;
  };
  paymentMethod: PaymentMethod;
  paymentMethodAvailable: boolean;
  notes?: string | null;
  totals: { originalSubTotal: number; originalDeliveryFee: number; originalTotal: number; subTotal: number; deliveryFee: number; total: number; vatAmount: number };
  hasUnavailableItems: boolean;
  hasOptionChanges: boolean;
  hasPriceChanges: boolean;
  orderableItemCount: number;
  canConfirmDirectly: boolean;
  checkedAt: string;
}

/** Checkout details carried from a reorder into the cart page when the customer chooses "Edit details". */
export interface CheckoutPrefill {
  customerName: string;
  customerPhone: string;
  customerEmail?: string | null;
  deliveryType: 'delivery' | 'pickup';
  deliveryZoneId?: string | null;
  latitude?: number | null;
  longitude?: number | null;
  addressText?: string | null;
  notes?: string | null;
  paymentMethod?: PaymentMethod | null;
}
