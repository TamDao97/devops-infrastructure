import { Component, inject, OnInit, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ApiService, ChaosServiceName } from '../../core/api.service';
import { ConfigService } from '../../core/config.service';
import { errorMessage } from '../../core/error-utils';
import {
  ChaosPreset,
  ChaosRequest,
  ChaosSnapshot,
  QueryExplainResult
} from '../../core/models';
import { ToastService } from '../../core/toast.service';
import { Icon, IconName } from '../../shared/icon';

interface ChaosServiceDefinition {
  key: ChaosServiceName;
  title: string;
  icon: IconName;
  role: string;
  description: string;
}

interface CustomChaos {
  latencyMs: number | null;
  errorRatePercent: number | null;
  failNext: number | null;
  durationSeconds: number | null;
}

type LabMode = 'optimized' | 'naive';

@Component({
  selector: 'app-ops-page',
  imports: [FormsModule, Icon],
  templateUrl: './ops.html',
  styleUrl: './ops.css'
})
export class OpsPage implements OnInit {
  private readonly api = inject(ApiService);
  private readonly toast = inject(ToastService);

  readonly config = inject(ConfigService);

  readonly services: ChaosServiceDefinition[] = [
    {
      key: 'catalog',
      title: 'Catalog',
      icon: 'database',
      role: 'MongoDB reads · $text index · stock ledger',
      description:
        'Inject latency hoặc lỗi vào đọc sản phẩm và reserve/release stock. Đây là nơi query lab đo docsExamined.'
    },
    {
      key: 'orders',
      title: 'Orders',
      icon: 'cart',
      role: 'Saga orchestration · outbox · HTTP clients',
      description:
        'Lỗi ở đây làm order fail sau khi reserve stock, buộc compensation release stock và void payment.'
    },
    {
      key: 'payments',
      title: 'Payments',
      icon: 'credit-card',
      role: 'Authorize · void · idempotency',
      description:
        'Cho Orders thấy retry, circuit breaker và compensation hoạt động thế nào khi payment chậm hoặc lỗi.'
    },
    {
      key: 'notifications',
      title: 'Notifications',
      icon: 'bell',
      role: 'RabbitMQ consumer · idempotent writes',
      description:
        'Lỗi consumer khiến message bị requeue/DLQ. Quan sát queue depth, consumer metrics và log trace.'
    }
  ];

  readonly presets: { value: ChaosPreset; label: string; hint: string }[] = [
    { value: 'off', label: 'Off', hint: 'reset toàn bộ' },
    { value: 'latency-2s', label: 'Latency 2s', hint: 'chậm vừa' },
    { value: 'latency-5s', label: 'Latency 5s', hint: 'vượt timeout' },
    { value: 'errors-100', label: 'Errors 100%', hint: 'fail toàn bộ' },
    { value: 'flaky-30', label: 'Flaky 30%', hint: 'lỗi ngẫu nhiên' },
    { value: 'fail-next-5', label: 'Fail next 5', hint: '5 request kế tiếp' }
  ];

  readonly snapshots = signal<Record<ChaosServiceName, ChaosSnapshot | null>>({
    catalog: null,
    orders: null,
    payments: null,
    notifications: null
  });

  readonly busy = signal<Record<ChaosServiceName, boolean>>({
    catalog: false,
    orders: false,
    payments: false,
    notifications: false
  });

  readonly cardErrors = signal<Record<ChaosServiceName, string>>({
    catalog: '',
    orders: '',
    payments: '',
    notifications: ''
  });

  readonly loadingAll = signal(false);

  readonly custom: Record<ChaosServiceName, CustomChaos> = {
    catalog: { latencyMs: 1500, errorRatePercent: 0, failNext: 0, durationSeconds: 120 },
    orders: { latencyMs: 0, errorRatePercent: 50, failNext: 0, durationSeconds: 120 },
    payments: { latencyMs: 0, errorRatePercent: 0, failNext: 3, durationSeconds: 0 },
    notifications: { latencyMs: 0, errorRatePercent: 30, failNext: 0, durationSeconds: 60 }
  };

  readonly labResults = signal<Record<LabMode, QueryExplainResult | null>>({
    optimized: null,
    naive: null
  });

  readonly labBusy = signal<Record<LabMode, boolean>>({
    optimized: false,
    naive: false
  });

  readonly labError = signal('');
  labSearch = 'wireless headphones';
  labCategory = '';

  ngOnInit(): void {
    void this.loadAll();
    void this.runLab('optimized');
  }

  async loadAll(): Promise<void> {
    this.loadingAll.set(true);
    await Promise.all(this.services.map((service) => this.refresh(service.key)));
    this.loadingAll.set(false);
  }

  async refresh(service: ChaosServiceName): Promise<void> {
    this.setCardError(service, '');

    try {
      const snapshot = await this.api.getChaos(service);
      this.patchSnapshot(service, snapshot);
    } catch (error) {
      this.setCardError(service, errorMessage(error));
    }
  }

  async applyPreset(service: ChaosServiceName, preset: ChaosPreset): Promise<void> {
    await this.update(service, { preset }, `Đã áp preset ${preset} cho ${service}.`);
  }

  async applyCustom(service: ChaosServiceName): Promise<void> {
    const values = this.custom[service];
    const request: ChaosRequest = {
      latencyMs: values.latencyMs ?? 0,
      errorRatePercent: values.errorRatePercent ?? 0,
      failNext: values.failNext ?? 0,
      durationSeconds: values.durationSeconds ?? 0
    };

    await this.update(service, request, `Đã áp custom chaos cho ${service}.`);
  }

  async reset(service: ChaosServiceName): Promise<void> {
    this.setBusy(service, true);
    this.setCardError(service, '');

    try {
      const snapshot = await this.api.resetChaos(service);
      this.patchSnapshot(service, snapshot);
      this.toast.success(`Đã reset chaos cho ${service}.`);
    } catch (error) {
      const message = errorMessage(error);
      this.setCardError(service, message);
      this.toast.error(message);
    } finally {
      this.setBusy(service, false);
    }
  }

  async resetAll(): Promise<void> {
    this.loadingAll.set(true);

    try {
      for (const service of this.services) {
        await this.reset(service.key);
      }
      this.toast.success('Đã reset chaos trên toàn bộ service.');
    } finally {
      this.loadingAll.set(false);
    }
  }

  isActive(snapshot: ChaosSnapshot | null): boolean {
    if (!snapshot) {
      return false;
    }

    return (
      snapshot.latencyMs > 0 ||
      snapshot.errorRatePercent > 0 ||
      snapshot.failNext > 0
    );
  }

  isPresetActive(snapshot: ChaosSnapshot | null, preset: ChaosPreset): boolean {
    if (preset === 'off') {
      return !this.isActive(snapshot);
    }

    return snapshot?.preset === preset;
  }

  relativeTime(value: string | null | undefined): string {
    if (!value) {
      return '—';
    }

    const diffSeconds = Math.max(0, Math.floor((Date.now() - new Date(value).getTime()) / 1000));

    if (diffSeconds < 60) {
      return 'vừa xong';
    }

    const minutes = Math.floor(diffSeconds / 60);
    if (minutes < 60) {
      return `${minutes} phút trước`;
    }

    const hours = Math.floor(minutes / 60);
    return hours < 24 ? `${hours} giờ trước` : `${Math.floor(hours / 24)} ngày trước`;
  }

  async runLab(mode: LabMode): Promise<void> {
    this.labBusy.update((all) => ({ ...all, [mode]: true }));
    this.labError.set('');

    try {
      const result = await this.api.explain({
        search: this.labSearch.trim() || undefined,
        category: this.labCategory || undefined,
        page: 1,
        pageSize: 20,
        mode
      });

      this.labResults.update((all) => ({ ...all, [mode]: result }));
    } catch (error) {
      this.labError.set(errorMessage(error));
    } finally {
      this.labBusy.update((all) => ({ ...all, [mode]: false }));
    }
  }

  async compareLab(): Promise<void> {
    await Promise.all([this.runLab('optimized'), this.runLab('naive')]);
  }

  useExample(term: string): void {
    this.labSearch = term;
    void this.compareLab();
  }

  private async update(
    service: ChaosServiceName,
    request: ChaosRequest,
    message: string
  ): Promise<void> {
    this.setBusy(service, true);
    this.setCardError(service, '');

    try {
      const snapshot = await this.api.setChaos(service, request);
      this.patchSnapshot(service, snapshot);
      this.toast.success(message);
    } catch (error) {
      const errorText = errorMessage(error);
      this.setCardError(service, errorText);
      this.toast.error(errorText);
    } finally {
      this.setBusy(service, false);
    }
  }

  private patchSnapshot(service: ChaosServiceName, snapshot: ChaosSnapshot): void {
    this.snapshots.update((all) => ({ ...all, [service]: snapshot }));
  }

  private setBusy(service: ChaosServiceName, value: boolean): void {
    this.busy.update((all) => ({ ...all, [service]: value }));
  }

  private setCardError(service: ChaosServiceName, message: string): void {
    this.cardErrors.update((all) => ({ ...all, [service]: message }));
  }
}
