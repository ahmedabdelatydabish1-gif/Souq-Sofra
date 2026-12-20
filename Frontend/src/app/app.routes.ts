import { Routes } from '@angular/router';
import { authGuard, roleGuard } from './core/guards/auth.guard';
import { customerGuard } from './core/guards/customer.guard';

export const routes: Routes = [
  // Public storefront screens load only when the visitor opens them.
  { path: '', loadComponent: () => import('./features/public/pages/home/home.component').then(m => m.HomeComponent) },
  { path: 'menu', loadComponent: () => import('./features/public/pages/menu/menu.component').then(m => m.MenuComponent) },
  { path: 'product/:id', loadComponent: () => import('./features/public/pages/product-detail/product-detail.component').then(m => m.ProductDetailComponent) },
  { path: 'cart', loadComponent: () => import('./features/public/pages/cart/cart-page.component').then(m => m.CartPageComponent) },
  { path: 'checkout', redirectTo: 'cart', pathMatch: 'full' },
  { path: 'contact', loadComponent: () => import('./features/public/pages/contact/contact.component').then(m => m.ContactComponent) },
  { path: 'policies/refund', data: { policy: 'refund' }, loadComponent: () => import('./features/public/pages/policies/policy-page.component').then(m => m.PolicyPageComponent) },
  { path: 'policies/delivery', data: { policy: 'delivery' }, loadComponent: () => import('./features/public/pages/policies/policy-page.component').then(m => m.PolicyPageComponent) },
  { path: 'policies/terms', data: { policy: 'terms' }, loadComponent: () => import('./features/public/pages/policies/policy-page.component').then(m => m.PolicyPageComponent) },
  { path: 'policies/privacy', data: { policy: 'privacy' }, loadComponent: () => import('./features/public/pages/policies/policy-page.component').then(m => m.PolicyPageComponent) },
  { path: 'policies', redirectTo: 'policies/terms', pathMatch: 'full' },
  { path: 'order/:id/receipt', loadComponent: () => import('./features/public/pages/receipt/receipt.component').then(m => m.ReceiptComponent) },
  { path: 'order/:id', loadComponent: () => import('./features/public/pages/order-status/order-status.component').then(m => m.OrderStatusComponent) },
  { path: 'payment/success', loadComponent: () => import('./features/public/pages/payment-return/payment-return.component').then(m => m.PaymentReturnComponent) },
  { path: 'payment/cancel', loadComponent: () => import('./features/public/pages/payment-return/payment-return.component').then(m => m.PaymentReturnComponent) },

  // Customer account
  { path: 'account/login', loadComponent: () => import('./features/account/pages/customer-login.component').then(m => m.CustomerLoginComponent) },
  { path: 'account/orders', canActivate: [customerGuard], loadComponent: () => import('./features/account/pages/my-orders.component').then(m => m.MyOrdersComponent) },
  { path: 'account/orders/:id', canActivate: [customerGuard], loadComponent: () => import('./features/account/pages/my-order-detail.component').then(m => m.MyOrderDetailComponent) },
  { path: 'account/orders/:id/reorder', canActivate: [customerGuard], loadComponent: () => import('./features/account/pages/reorder-review.component').then(m => m.ReorderReviewComponent) },
  { path: 'account', redirectTo: 'account/orders', pathMatch: 'full' },

  // Admin routes remain protected; their screen code is fetched only after navigation.
  { path: 'admin/login', loadComponent: () => import('./features/admin/pages/login/admin-login.component').then(m => m.AdminLoginComponent) },
  { path: 'admin', loadComponent: () => import('./features/admin/pages/dashboard/dashboard.component').then(m => m.DashboardComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'dashboard.view' } },
  { path: 'admin/orders', loadComponent: () => import('./features/admin/pages/orders/admin-orders.component').then(m => m.AdminOrdersComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'orders.view' } },
  { path: 'admin/all-orders', loadComponent: () => import('./features/admin/pages/all-orders/admin-all-orders.component').then(m => m.AdminAllOrdersComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'orders.view' } },
  { path: 'admin/payments', loadComponent: () => import('./features/admin/pages/payments/admin-payments.component').then(m => m.AdminPaymentsComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'payments.view' } },
  { path: 'admin/products', loadComponent: () => import('./features/admin/pages/products/admin-products.component').then(m => m.AdminProductsComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'products.view' } },
  { path: 'admin/categories', loadComponent: () => import('./features/admin/pages/categories/admin-categories.component').then(m => m.AdminCategoriesComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'categories.view' } },
  { path: 'admin/addons', loadComponent: () => import('./features/admin/pages/addons/admin-addons.component').then(m => m.AdminAddonsComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'addons.view' } },
  { path: 'admin/settings', loadComponent: () => import('./features/admin/pages/settings/admin-settings.component').then(m => m.AdminSettingsComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'settings.view' } },
  { path: 'admin/delivery-settings', loadComponent: () => import('./features/admin/pages/delivery-settings/admin-delivery-settings.component').then(m => m.AdminDeliverySettingsComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'settings.view' } },
  { path: 'admin/analytics', loadComponent: () => import('./features/admin/pages/analytics/admin-analytics.component').then(m => m.AdminAnalyticsComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'analytics.view' } },
  { path: 'admin/export', loadComponent: () => import('./features/admin/pages/export/admin-export.component').then(m => m.AdminExportComponent), canActivate: [authGuard, roleGuard], data: { roles: ['Admin', 'SuperAdmin'] } },
  { path: 'admin/developer-logs', loadComponent: () => import('./features/admin/pages/developer-logs/developer-logs.component').then(m => m.DeveloperLogsComponent), canActivate: [authGuard, roleGuard], data: { roles: ['SuperAdmin'], developerOnly: true } },
  { path: 'admin/reviews', loadComponent: () => import('./features/admin/pages/reviews/admin-reviews.component').then(m => m.AdminReviewsComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'reviews.view' } },
  { path: 'admin/staff', loadComponent: () => import('./features/admin/pages/staff/admin-staff.component').then(m => m.AdminStaffComponent), canActivate: [authGuard, roleGuard], data: { roles: ['User', 'Admin', 'SuperAdmin'], permission: 'users.view' } },

  // Fallback
  { path: '**', redirectTo: '' }
];
