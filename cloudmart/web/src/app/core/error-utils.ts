import { HttpErrorResponse } from '@angular/common/http';
import { ProblemDetails } from './models';

export function errorMessage(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    if (error.status === 0) {
      return 'Không kết nối được API. Kiểm tra gateway/container và thử lại.';
    }

    const body = error.error as ProblemDetails | string | null;

    if (typeof body === 'string' && body.trim()) {
      return body;
    }

    if (body && typeof body === 'object') {
      if (body.errors) {
        const messages = Object.values(body.errors).flat().filter(Boolean);
        if (messages.length > 0) {
          return messages.join(' ');
        }
      }

      if (body.detail) {
        return body.detail;
      }

      if (body.title) {
        return body.title;
      }
    }

    if (error.status === 401) {
      return 'Phiên đăng nhập đã hết hạn hoặc thông tin đăng nhập không hợp lệ.';
    }

    if (error.status === 403) {
      return 'Bạn không có quyền thực hiện thao tác này.';
    }

    if (error.status === 429) {
      return 'Gateway đang giới hạn tần suất. Chờ vài giây rồi thử lại.';
    }

    return `Yêu cầu thất bại (HTTP ${error.status}).`;
  }

  if (error instanceof Error) {
    return error.message;
  }

  return 'Đã xảy ra lỗi không xác định.';
}
