import { Routes } from '@angular/router';
import { adminGuard, authGuard, guestGuard } from './core/guards';
import { Layout } from './layout/layout';

export const routes: Routes = [
  {
    path: 'login',
    canActivate: [guestGuard],
    title: 'Đăng nhập · CloudMart',
    loadComponent: () => import('./pages/login/login').then((module) => module.LoginPage)
  },
  {
    path: '',
    component: Layout,
    canActivate: [authGuard],
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'catalog' },
      {
        path: 'catalog',
        title: 'Catalog · CloudMart',
        loadComponent: () =>
          import('./pages/catalog/catalog').then((module) => module.CatalogPage)
      },
      {
        path: 'orders',
        title: 'Orders · CloudMart',
        loadComponent: () =>
          import('./pages/orders/orders').then((module) => module.OrdersPage)
      },
      {
        path: 'notifications',
        title: 'Notifications · CloudMart',
        loadComponent: () =>
          import('./pages/notifications/notifications').then(
            (module) => module.NotificationsPage
          )
      },
      {
        path: 'ops',
        canActivate: [adminGuard],
        title: 'Ops & chaos · CloudMart',
        loadComponent: () => import('./pages/ops/ops').then((module) => module.OpsPage)
      }
    ]
  },
  {
    path: '**',
    title: 'Không tìm thấy trang · CloudMart',
    loadComponent: () =>
      import('./pages/not-found/not-found').then((module) => module.NotFoundPage)
  }
];
