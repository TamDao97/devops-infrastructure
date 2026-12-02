import { Injectable, signal } from '@angular/core';

export interface RuntimeConfig {
  apiBaseUrl: string;
  grafanaUrl: string;
  prometheusUrl: string;
  alertmanagerUrl: string;
  tempoUrl: string;
  rabbitmqUrl: string;
  mongoExpressUrl: string;
}

const DEFAULTS: RuntimeConfig = {
  apiBaseUrl: '',
  grafanaUrl: 'http://localhost:3010',
  prometheusUrl: 'http://localhost:9095',
  alertmanagerUrl: 'http://localhost:9096',
  tempoUrl: 'http://localhost:3205',
  rabbitmqUrl: 'http://localhost:15672',
  mongoExpressUrl: 'http://localhost:8089'
};

@Injectable({ providedIn: 'root' })
export class ConfigService {
  private readonly state = signal<RuntimeConfig>(DEFAULTS);

  readonly config = this.state.asReadonly();

  async load(): Promise<void> {
    try {
      const response = await fetch('config.json', { cache: 'no-store' });
      if (!response.ok) {
        return;
      }

      const loaded = (await response.json()) as Partial<RuntimeConfig>;
      this.state.set({ ...DEFAULTS, ...loaded });
    } catch {
      // Local development without config.json still works through the dev proxy.
    }
  }

  get apiBaseUrl(): string {
    return this.state().apiBaseUrl.replace(/\/+$/, '');
  }
}
