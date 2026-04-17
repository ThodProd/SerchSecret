export type WebHostMessage = { type: string; stateRev?: number; payload?: unknown };

export function isWebView2Host(): boolean {
  return typeof window !== 'undefined' && !!(window as unknown as { chrome?: { webview?: { postMessage?: (m: string) => void } } }).chrome?.webview?.postMessage;
}

export function postToHost(message: WebHostMessage): void {
  const wv = (window as unknown as { chrome?: { webview?: { postMessage: (m: string) => void } } }).chrome?.webview;
  if (!wv?.postMessage) return;
  wv.postMessage(JSON.stringify(message));
}

export function subscribeHostMessages(handler: (msg: WebHostMessage) => void): () => void {
  const wv = (window as unknown as { chrome?: { webview?: { addEventListener: (e: string, fn: (ev: MessageEvent) => void) => void; removeEventListener: (e: string, fn: (ev: MessageEvent) => void) => void } } }).chrome?.webview;
  if (!wv?.addEventListener) return () => {};

  const fn = (ev: MessageEvent) => {
    try {
      const raw = ev.data;
      const parsed = typeof raw === 'string' ? (JSON.parse(raw) as WebHostMessage) : (raw as WebHostMessage);
      if (parsed && typeof parsed === 'object' && 'type' in parsed) handler(parsed);
    } catch {
      /* ignore */
    }
  };
  wv.addEventListener('message', fn);
  return () => wv.removeEventListener('message', fn);
}
