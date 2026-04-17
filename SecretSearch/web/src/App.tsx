import { AnimatePresence, motion } from 'framer-motion';
import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { isWebView2Host, postToHost, subscribeHostMessages } from './hostBridge';

type ProcessingState = 'pending' | 'processing' | 'match' | 'noMatch' | 'timeout' | 'error' | 'skipped';

type ContentFile = {
  id: string;
  index: number;
  fileName: string;
  extension: string;
  kindLabel: string;
  filePath: string;
  size: number;
  lastModified: string;
  keyword: string;
  statusLabel: string;
  processingState: ProcessingState;
  matchInTopRegion?: boolean;
  isInArchive?: boolean;
  isArchiveSummary?: boolean;
  isCurrentFile?: boolean;
};

type IndexRoot = {
  id: string;
  displayName: string;
  prefix: string;
  isChecked: boolean;
  isCustom: boolean;
};

type IndexResult = {
  id: string;
  name: string;
  path: string;
  size: number;
  dateModified: string;
  location: string;
};

type PresetsState = Record<string, boolean>;

type HostPayload = {
  activeTab: number;
  content: {
    searchRoots: string[];
    newRootPath: string;
    customKeywords: string[];
    customExtensions: string[];
    newKeyword: string;
    newExtension: string;
    contentFilterDraft: string;
    appliedContentFilter: string;
    searchPdf: boolean;
    searchWord: boolean;
    searchExcel: boolean;
    searchArchives: boolean;
    presets: PresetsState;
    files: ContentFile[];
    contentFilesCapped?: boolean;
    selectedFilePath?: string | null;
    isSearching: boolean;
    processedFilesCount: number;
    totalFilesCount: number;
    currentFilePath: string;
    statusText: string;
    currentStageText: string;
    foundFilesCount: number;
    isPreviewLoading: boolean;
    previewLoadingMessage: string;
    webPreviewPlainText: string;
    webPreviewKeywords: string[];
    isDeleteOverlayVisible: boolean;
    deleteProgressCurrent: number;
    deleteProgressTotal: number;
    deleteProgressText: string;
    currentDeletionStatus: string;
  };
  index: {
    roots: IndexRoot[];
    searchText: string;
    isBusy: boolean;
    visibleResultsCount: number;
    totalIndexedCount: number;
    resultsCapped?: boolean;
    selectedResultPath?: string | null;
    results: IndexResult[];
  };
};

const emptyPresets = (): PresetsState => ({
  dsp: true,
  dspUsage: true,
  secret: true,
  topSecret: false,
  sovSecret: false,
  spacedSecret: false,
  dou: true,
  memorandum: true,
  grif: true
});

const formatBytes = (value: number) => {
  if (value < 1024) return `${value} B`;
  if (value < 1024 ** 2) return `${(value / 1024).toFixed(1)} KB`;
  if (value < 1024 ** 3) return `${(value / 1024 ** 2).toFixed(1)} MB`;
  return `${(value / 1024 ** 3).toFixed(1)} GB`;
};

const formatDate = (iso: string) => {
  if (!iso) return '—';
  try {
    return new Intl.DateTimeFormat('ru-RU', {
      day: '2-digit',
      month: '2-digit',
      year: 'numeric',
      hour: '2-digit',
      minute: '2-digit'
    }).format(new Date(iso));
  } catch {
    return iso;
  }
};

const presetLabels: { key: keyof ReturnType<typeof emptyPresets>; label: string }[] = [
  { key: 'dsp', label: 'ДСП' },
  { key: 'dspUsage', label: 'Для служебного пользования' },
  { key: 'secret', label: 'Секретно' },
  { key: 'topSecret', label: 'Совершенно секретно' },
  { key: 'sovSecret', label: 'Сов. секренто' },
  { key: 'spacedSecret', label: 'С Е К Р Е Т Н О' },
  { key: 'dou', label: 'доу' },
  { key: 'memorandum', label: 'Меморандум' },
  { key: 'grif', label: 'Гриф' }
];

export default function App() {
  const host = isWebView2Host();

  const [activeTab, setActiveTab] = useState<'scan' | 'index'>('scan');

  const [searchRoots, setSearchRoots] = useState<string[]>([]);
  const [newRootPath, setNewRootPath] = useState('');
  const [searchPdf, setSearchPdf] = useState(true);
  const [searchWord, setSearchWord] = useState(true);
  const [searchExcel, setSearchExcel] = useState(true);
  const [searchArchives, setSearchArchives] = useState(true);
  const [customExtensions, setCustomExtensions] = useState<string[]>([]);
  const [newExtension, setNewExtension] = useState('');
  const [presets, setPresets] = useState<PresetsState>(emptyPresets);
  const [customKeywords, setCustomKeywords] = useState<string[]>([]);
  const [newKeyword, setNewKeyword] = useState('');

  const [contentFiles, setContentFiles] = useState<ContentFile[]>([]);
  const [contentFilesCapped, setContentFilesCapped] = useState(false);
  const [selectedFileId, setSelectedFileId] = useState<string>('');
  const [selectedForDelete, setSelectedForDelete] = useState<string[]>([]);
  const [contentFilterDraft, setContentFilterDraft] = useState('');
  const [appliedFilter, setAppliedFilter] = useState('');
  const [isSearching, setIsSearching] = useState(false);
  const [processedFilesCount, setProcessedFilesCount] = useState(0);
  const [totalFilesCount, setTotalFilesCount] = useState(0);
  const [currentFilePath, setCurrentFilePath] = useState('');
  const [statusText, setStatusText] = useState('');
  const [currentStageText, setCurrentStageText] = useState('');
  const [isPreviewLoading, setIsPreviewLoading] = useState(false);
  const [previewLoadingMessage, setPreviewLoadingMessage] = useState('');
  const [webPreviewPlainText, setWebPreviewPlainText] = useState('');
  const [webPreviewKeywords, setWebPreviewKeywords] = useState<string[]>([]);

  const [isDeleteOverlayVisible, setDeleteOverlayVisible] = useState(false);
  const [deleteProgressCurrent, setDeleteProgressCurrent] = useState(0);
  const [deleteProgressMaximum, setDeleteProgressMaximum] = useState(0);
  const [currentDeletionStatus, setCurrentDeletionStatus] = useState('');

  const [indexRoots, setIndexRoots] = useState<IndexRoot[]>([]);
  const [indexResults, setIndexResults] = useState<IndexResult[]>([]);
  const [indexCapped, setIndexCapped] = useState(false);
  const [indexTotal, setIndexTotal] = useState(0);
  const [indexSearchText, setIndexSearchText] = useState('');
  const [isIndexing, setIsIndexing] = useState(false);
  const [visibleIndexCount, setVisibleIndexCount] = useState(0);

  const indexSearchDebounce = useRef<number | null>(null);
  /** Отсев устаревших ui.state (дебаунс хоста vs клик по вкладке). */
  const lastStateRevRef = useRef(0);

  const applyHost = useCallback((p: HostPayload) => {
    setActiveTab(p.activeTab === 1 ? 'index' : 'scan');
    const c = p.content;
    setSearchRoots(c.searchRoots);
    setNewRootPath(c.newRootPath);
    setCustomKeywords(c.customKeywords);
    setCustomExtensions(c.customExtensions);
    setNewKeyword(c.newKeyword);
    setNewExtension(c.newExtension);
    setContentFilterDraft(c.contentFilterDraft);
    setAppliedFilter(c.appliedContentFilter);
    setSearchPdf(c.searchPdf);
    setSearchWord(c.searchWord);
    setSearchExcel(c.searchExcel);
    setSearchArchives(c.searchArchives);
    setPresets({ ...emptyPresets(), ...c.presets });
    setContentFiles(
      (c.files ?? []).map((f) => ({
        ...f,
        processingState: (f.processingState as ProcessingState) || 'pending'
      }))
    );
    setContentFilesCapped(!!c.contentFilesCapped);
    setSelectedFileId(c.selectedFilePath || '');
    setIsSearching(c.isSearching);
    setProcessedFilesCount(c.processedFilesCount);
    setTotalFilesCount(c.totalFilesCount);
    setCurrentFilePath(c.currentFilePath);
    setStatusText(c.statusText);
    setCurrentStageText(c.currentStageText);
    setIsPreviewLoading(c.isPreviewLoading);
    setPreviewLoadingMessage(c.previewLoadingMessage);
    setWebPreviewPlainText(c.webPreviewPlainText ?? '');
    setWebPreviewKeywords(c.webPreviewKeywords ?? []);
    setDeleteOverlayVisible(c.isDeleteOverlayVisible);
    setDeleteProgressCurrent(c.deleteProgressCurrent);
    setDeleteProgressMaximum(Math.max(1, c.deleteProgressTotal));
    setCurrentDeletionStatus(c.currentDeletionStatus);

    const i = p.index;
    setIndexRoots(i.roots ?? []);
    setIndexResults(i.results ?? []);
    setIndexSearchText(i.searchText ?? '');
    setIsIndexing(i.isBusy);
    setVisibleIndexCount(i.visibleResultsCount);
    setIndexCapped(!!i.resultsCapped);
    setIndexTotal(i.totalIndexedCount ?? 0);
  }, []);

  useEffect(() => {
    if (!host) return;
    const unsub = subscribeHostMessages((msg) => {
      if (msg.type === 'ui.state' && msg.payload) {
        const sr = typeof msg.stateRev === 'number' ? msg.stateRev : 0;
        if (sr > 0 && sr < lastStateRevRef.current) return;
        if (sr > 0) lastStateRevRef.current = Math.max(lastStateRevRef.current, sr);
        applyHost(msg.payload as HostPayload);
      }
      if (msg.type === 'ui.error' && msg.payload && typeof msg.payload === 'object' && msg.payload !== null && 'message' in msg.payload) {
        const m = (msg.payload as { message?: string }).message;
        if (m) setStatusText(m);
      }
    });
    postToHost({ type: 'host.ready' });
    return unsub;
  }, [host, applyHost]);

  const filteredContent = useMemo(() => {
    const q = appliedFilter.trim().toLowerCase();
    if (!q) return contentFiles;
    return contentFiles.filter(
      (f) =>
        f.fileName.toLowerCase().includes(q) ||
        f.filePath.toLowerCase().includes(q) ||
        f.keyword.toLowerCase().includes(q) ||
        f.statusLabel.toLowerCase().includes(q)
    );
  }, [contentFiles, appliedFilter]);

  const selectedFile = useMemo(
    () => contentFiles.find((file) => file.id === selectedFileId) ?? null,
    [contentFiles, selectedFileId]
  );

  const selectedPath = (selectedFileId || '').trim();
  const previewTitle = useMemo(() => {
    if (selectedFile) return selectedFile.fileName;
    if (!selectedPath) return '';
    const parts = selectedPath.split(/[/\\]/);
    return parts[parts.length - 1] || selectedPath;
  }, [selectedFile, selectedPath]);

  const foundFilesCount = filteredContent.filter((f) => f.processingState === 'match').length;

  const toggleDeleteSelection = (id: string) => {
    setSelectedForDelete((prev) => (prev.includes(id) ? prev.filter((item) => item !== id) : [...prev, id]));
  };

  const patchContent = (partial: Record<string, unknown>) => {
    if (host) postToHost({ type: 'host.content.patchSettings', payload: partial });
    else {
      if ('searchPdf' in partial) setSearchPdf(!!partial.searchPdf);
      if ('searchWord' in partial) setSearchWord(!!partial.searchWord);
      if ('searchExcel' in partial) setSearchExcel(!!partial.searchExcel);
      if ('searchArchives' in partial) setSearchArchives(!!partial.searchArchives);
      if ('newRootPath' in partial && typeof partial.newRootPath === 'string') setNewRootPath(partial.newRootPath);
      if ('newKeyword' in partial && typeof partial.newKeyword === 'string') setNewKeyword(partial.newKeyword);
      if ('newExtension' in partial && typeof partial.newExtension === 'string') setNewExtension(partial.newExtension);
      if ('presets' in partial && partial.presets) setPresets((p) => ({ ...p, ...(partial.presets as PresetsState) }));
    }
  };

  const sendIndexSearch = (text: string) => {
    if (host) postToHost({ type: 'host.index.setSearchText', payload: { text } });
  };

  const onIndexSearchChange = (text: string) => {
    setIndexSearchText(text);
    if (!host) return;
    if (indexSearchDebounce.current) window.clearTimeout(indexSearchDebounce.current);
    indexSearchDebounce.current = window.setTimeout(() => sendIndexSearch(text), 160);
  };

  const rowBg = (file: ContentFile, isSelected: boolean) => {
    if (isSelected) return 'bg-sky-50';
    if (file.isArchiveSummary) return 'bg-amber-50';
    if (file.isInArchive) return 'bg-purple-50';
    if (file.isCurrentFile) return 'bg-blue-100';
    if (file.matchInTopRegion && file.processingState === 'match') return 'bg-pink-100';
    if (file.processingState === 'match') return 'bg-red-50';
    if (file.processingState === 'noMatch') return 'bg-emerald-50';
    if (file.processingState === 'timeout') return 'bg-amber-50';
    if (file.processingState === 'error') return 'bg-yellow-100';
    return 'hover:bg-slate-50';
  };

  const progressMax = totalFilesCount > 0 ? totalFilesCount : Math.max(1, contentFiles.length || 1);
  const progressVal = totalFilesCount > 0 ? processedFilesCount : processedFilesCount;

  return (
    <div className="flex h-full min-h-0 flex-col bg-slate-50 text-slate-900">
      <header className="flex w-full flex-shrink-0 items-center justify-between border-b border-slate-200 bg-white/95 px-4 py-3 backdrop-blur">
        <div className="flex w-full items-center justify-between">
          <div className="flex items-center gap-3">
            <motion.div
              className="h-2.5 w-2.5 rounded-full bg-sky-500"
              animate={{ opacity: [0.5, 1, 0.5] }}
              transition={{ duration: 1.8, repeat: Infinity, ease: 'easeInOut' }}
            />
            <h1 className="text-xl font-semibold tracking-tight">СканСекретки</h1>
            <span className="text-sm text-slate-500">v1.0</span>
          </div>
          <button
            type="button"
            className="text-sm text-slate-600 transition hover:text-slate-900"
            onClick={() => (host ? postToHost({ type: 'host.backups.open' }) : undefined)}
          >
            Бэкапы: Управление...
          </button>
        </div>
      </header>

      <main className="flex min-h-0 flex-1 flex-col gap-2 px-3 py-2">
        <div className="flex flex-shrink-0 gap-2 border-b border-slate-200 pb-2">
          <button
            type="button"
            onClick={() => {
              setActiveTab('scan');
              if (host) postToHost({ type: 'host.setTab', payload: 0 });
            }}
            className={`border-b-2 px-3 py-2 text-sm font-medium transition ${
              activeTab === 'scan' ? 'border-sky-500 text-slate-900' : 'border-transparent text-slate-500 hover:text-slate-700'
            }`}
          >
            Поиск и анализ
          </button>
          <button
            type="button"
            onClick={() => {
              setActiveTab('index');
              if (host) postToHost({ type: 'host.setTab', payload: 1 });
            }}
            className={`border-b-2 px-3 py-2 text-sm font-medium transition ${
              activeTab === 'index' ? 'border-sky-500 text-slate-900' : 'border-transparent text-slate-500 hover:text-slate-700'
            }`}
          >
            Индексный поиск файлов
          </button>
        </div>

        <div className="min-h-0 flex-1 overflow-hidden">
          {activeTab === 'scan' ? (
            <motion.section
              key="scan"
              initial={false}
              animate={{ opacity: 1 }}
              transition={{ duration: 0.12 }}
              className="grid h-full min-h-0 grid-cols-[minmax(280px,320px)_minmax(0,1fr)_minmax(300px,400px)] gap-3"
            >
              <aside className="min-h-0 space-y-3 overflow-y-auto pr-1">
                <section className="rounded-lg border border-slate-200 bg-white p-3">
                  <h2 className="mb-2 text-sm font-semibold">Папки и диски</h2>
                  <div className="flex gap-2">
                    <input
                      value={newRootPath}
                      onChange={(e) => {
                        const v = e.target.value;
                        setNewRootPath(v);
                        if (host) patchContent({ newRootPath: v });
                      }}
                      className="h-9 w-full rounded-md border border-slate-300 px-2 text-sm outline-none ring-sky-300 focus:ring"
                      placeholder="Введите путь"
                    />
                    <button
                      type="button"
                      onClick={() => {
                        if (host) postToHost({ type: 'host.content.pickRoot' });
                      }}
                      className="whitespace-nowrap rounded-md border border-slate-300 px-2 text-sm hover:bg-slate-50"
                    >
                      Выбрать…
                    </button>
                    <button
                      type="button"
                      onClick={() => {
                        if (host) postToHost({ type: 'host.content.addRoot', payload: { path: newRootPath.trim() } });
                      }}
                      className="rounded-md border border-slate-300 px-3 text-sm hover:bg-slate-50"
                    >
                      Добавить
                    </button>
                  </div>
                  <div className="mt-2 max-h-36 space-y-1 overflow-auto text-sm">
                    {searchRoots.map((root) => (
                      <div key={root} className="flex items-center gap-1 rounded px-1 py-0.5 hover:bg-slate-100">
                        <button
                          type="button"
                          className="block flex-1 rounded px-2 py-1.5 text-left text-sky-800"
                          onClick={() => {
                            if (host) postToHost({ type: 'host.content.setSelected', payload: { path: '' } });
                          }}
                        >
                          {root}
                        </button>
                        <button
                          type="button"
                          className="text-xs text-slate-400 hover:text-red-600"
                          onClick={() => host && postToHost({ type: 'host.content.removeRoot', payload: { path: root } })}
                        >
                          ×
                        </button>
                      </div>
                    ))}
                  </div>
                </section>

                <section className="rounded-lg border border-slate-200 bg-white p-3">
                  <h2 className="mb-2 text-sm font-semibold">Типы файлов</h2>
                  <div className="grid grid-cols-2 gap-y-2 text-sm">
                    <label className="flex items-center gap-2">
                      <input
                        type="checkbox"
                        checked={searchPdf}
                        onChange={(e) => patchContent({ searchPdf: e.target.checked })}
                      />
                      PDF
                    </label>
                    <label className="flex items-center gap-2">
                      <input
                        type="checkbox"
                        checked={searchWord}
                        onChange={(e) => patchContent({ searchWord: e.target.checked })}
                      />
                      Word
                    </label>
                    <label className="flex items-center gap-2">
                      <input
                        type="checkbox"
                        checked={searchExcel}
                        onChange={(e) => patchContent({ searchExcel: e.target.checked })}
                      />
                      Excel
                    </label>
                    <label className="flex items-center gap-2">
                      <input
                        type="checkbox"
                        checked={searchArchives}
                        onChange={(e) => patchContent({ searchArchives: e.target.checked })}
                      />
                      RAR/ZIP
                    </label>
                  </div>
                  <p className="mt-2 text-xs leading-relaxed text-slate-500">По умолчанию проверяются PDF, Word и Excel документы.</p>

                  <div className="mt-3 border-t border-slate-200 pt-3">
                    <h3 className="mb-2 text-xs font-semibold uppercase tracking-wide text-slate-500">Пользовательские расширения</h3>
                    <div className="flex gap-2">
                      <input
                        value={newExtension}
                        onChange={(e) => {
                          const v = e.target.value;
                          setNewExtension(v);
                          if (host) patchContent({ newExtension: v });
                        }}
                        className="h-8 w-full rounded-md border border-slate-300 px-2 text-sm"
                        placeholder="Например: .xml"
                      />
                      <button
                        type="button"
                        onClick={() => host && postToHost({ type: 'host.content.addExtension', payload: { text: newExtension.trim() } })}
                        className="rounded-md border border-slate-300 px-3 text-sm"
                      >
                        +
                      </button>
                    </div>
                    <div className="mt-2 flex flex-wrap gap-1.5">
                      {customExtensions.map((ext) => (
                        <button
                          key={ext}
                          type="button"
                          onClick={() => host && postToHost({ type: 'host.content.removeExtension', payload: { text: ext } })}
                          className="rounded border border-slate-200 px-2 py-1 text-xs hover:bg-red-50"
                        >
                          {ext} ×
                        </button>
                      ))}
                    </div>
                  </div>
                </section>

                <section className="rounded-lg border border-slate-200 bg-white p-3">
                  <h2 className="mb-2 text-sm font-semibold">Ключевые слова</h2>
                  <div className="space-y-1 text-sm">
                    {presetLabels.map(({ key, label }) => (
                      <label key={key} className="flex items-center gap-2">
                        <input
                          type="checkbox"
                          checked={!!presets[key]}
                          onChange={(e) => patchContent({ presets: { [key]: e.target.checked } })}
                        />
                        {label}
                      </label>
                    ))}
                  </div>

                  <div className="mt-3 border-t border-slate-200 pt-3">
                    <h3 className="mb-2 text-xs font-semibold uppercase tracking-wide text-slate-500">Пользовательские слова</h3>
                    <div className="flex gap-2">
                      <input
                        value={newKeyword}
                        onChange={(e) => {
                          const v = e.target.value;
                          setNewKeyword(v);
                          if (host) patchContent({ newKeyword: v });
                        }}
                        className="h-8 w-full rounded-md border border-slate-300 px-2 text-sm"
                        placeholder="Добавить слово"
                      />
                      <button
                        type="button"
                        onClick={() => host && postToHost({ type: 'host.content.addKeyword', payload: { text: newKeyword.trim() } })}
                        className="rounded-md border border-slate-300 px-3 text-sm"
                      >
                        +
                      </button>
                    </div>
                    <div className="mt-2 flex flex-wrap gap-1.5">
                      {customKeywords.map((word) => (
                        <button
                          key={word}
                          type="button"
                          onClick={() => host && postToHost({ type: 'host.content.removeKeyword', payload: { text: word } })}
                          className="rounded border border-slate-200 px-2 py-1 text-xs hover:bg-red-50"
                        >
                          {word} ×
                        </button>
                      ))}
                    </div>
                  </div>
                </section>

                <section className="rounded-lg border border-slate-200 bg-white p-3">
                  <h2 className="mb-2 text-sm font-semibold">Служебные действия</h2>
                  <div className="flex flex-wrap gap-2">
                    <button
                      type="button"
                      className="rounded-md border border-slate-300 px-2 py-1 text-xs hover:bg-slate-50"
                      onClick={() => host && postToHost({ type: 'host.content.cleanWordCache' })}
                    >
                      Очистить Word cache
                    </button>
                    <button
                      type="button"
                      className="rounded-md border border-slate-300 px-2 py-1 text-xs hover:bg-slate-50"
                      onClick={() => host && postToHost({ type: 'host.content.cleanExcelCache' })}
                    >
                      Очистить Excel cache
                    </button>
                  </div>
                </section>

                <section className="rounded-lg border border-slate-200 bg-white p-3">
                  <h2 className="mb-2 text-sm font-semibold">Управление поиском</h2>
                  <div className="flex flex-wrap gap-2">
                    <button
                      type="button"
                      onClick={() => host && postToHost({ type: 'host.content.startSearch' })}
                      className="rounded-md bg-sky-600 px-3 py-1.5 text-sm font-medium text-white hover:bg-sky-700 disabled:opacity-50"
                      disabled={!host || isSearching}
                    >
                      Поиск
                    </button>
                    <button
                      type="button"
                      onClick={() => host && postToHost({ type: 'host.content.stopSearch' })}
                      className="rounded-md border border-slate-300 px-3 py-1.5 text-sm hover:bg-slate-50"
                      disabled={!host}
                    >
                      Стоп
                    </button>
                    <button
                      type="button"
                      onClick={() => host && postToHost({ type: 'host.content.skipFile' })}
                      className="rounded-md border border-slate-300 px-3 py-1.5 text-sm hover:bg-slate-50"
                      disabled={!host}
                    >
                      Пропустить
                    </button>
                  </div>
                </section>
              </aside>

              <section className="flex min-h-0 flex-col rounded-lg border border-slate-200 bg-white">
                <div className="flex items-center gap-2 border-b border-slate-200 p-3">
                  <input
                    value={contentFilterDraft}
                    onChange={(e) => {
                      const v = e.target.value;
                      setContentFilterDraft(v);
                      if (host) postToHost({ type: 'host.content.setFilterDraft', payload: { draft: v } });
                    }}
                    placeholder="Фильтр по имени, пути или слову"
                    className="h-9 w-full rounded-md border border-slate-300 px-2 text-sm outline-none ring-sky-300 focus:ring"
                  />
                  <button
                    type="button"
                    onClick={() => host && postToHost({ type: 'host.content.applyFilter' })}
                    className="h-9 rounded-md border border-slate-300 px-3 text-sm hover:bg-slate-50"
                  >
                    Фильтр
                  </button>
                  <span className="text-sm text-slate-500">Совпадений: {foundFilesCount}</span>
                </div>

                {contentFilesCapped ? (
                  <p className="px-3 py-2 text-xs text-amber-700">Показаны не все строки: список обрезан для интерфейса.</p>
                ) : null}

                <div className="min-h-0 flex-1 overflow-auto">
                  <table className="w-full min-w-[900px] table-fixed text-sm">
                    <thead className="sticky top-0 bg-slate-50 text-slate-600">
                      <tr>
                        <th className="w-10 p-2 text-left"> </th>
                        <th className="w-10 p-2 text-left">#</th>
                        <th className="w-56 p-2 text-left">Файл</th>
                        <th className="w-20 p-2 text-left">Тип</th>
                        <th className="w-20 p-2 text-left">Расш.</th>
                        <th className="w-52 p-2 text-left">Статус</th>
                        <th className="w-24 p-2 text-left">Размер</th>
                        <th className="w-40 p-2 text-left">Изменен</th>
                        <th className="p-2 text-left">Путь</th>
                      </tr>
                    </thead>
                    <tbody>
                      {filteredContent.map((file) => (
                        <tr
                          key={file.id}
                          onClick={() => {
                            setSelectedFileId(file.id);
                            if (host) postToHost({ type: 'host.content.setSelected', payload: { path: file.filePath } });
                          }}
                          onDoubleClick={() => host && postToHost({ type: 'host.content.openFile', payload: { path: file.filePath } })}
                          className={`cursor-pointer border-t border-slate-100 transition ${rowBg(file, file.id === selectedFileId)}`}
                        >
                          <td className="p-2">
                            <input
                              type="checkbox"
                              checked={selectedForDelete.includes(file.id)}
                              onChange={() => toggleDeleteSelection(file.id)}
                              onClick={(event) => event.stopPropagation()}
                            />
                          </td>
                          <td className="p-2">{file.index}</td>
                          <td className="truncate p-2">{file.fileName}</td>
                          <td className="p-2">{file.kindLabel}</td>
                          <td className="p-2">{file.extension}</td>
                          <td className="truncate p-2">{file.statusLabel}</td>
                          <td className="p-2">{formatBytes(file.size)}</td>
                          <td className="p-2">{formatDate(file.lastModified)}</td>
                          <td className="truncate p-2" title={file.filePath}>
                            {file.filePath}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>

                <div className="space-y-2 border-t border-slate-200 p-3">
                  <div className="flex flex-wrap items-center justify-between gap-2 text-sm">
                    <span className="font-medium">{currentStageText}</span>
                    <div className="flex flex-wrap gap-2">
                      <button
                        type="button"
                        onClick={() => selectedPath && host && postToHost({ type: 'host.content.openFile', payload: { path: selectedPath } })}
                        className="rounded-md border border-slate-300 px-2 py-1 text-xs hover:bg-slate-50"
                        disabled={!selectedPath}
                      >
                        Открыть файл
                      </button>
                      <button
                        type="button"
                        onClick={() => selectedPath && host && postToHost({ type: 'host.content.openFolder', payload: { path: selectedPath } })}
                        className="rounded-md border border-slate-300 px-2 py-1 text-xs hover:bg-slate-50"
                        disabled={!selectedPath}
                      >
                        Папка
                      </button>
                      <button
                        type="button"
                        onClick={() => selectedPath && host && postToHost({ type: 'host.content.copyPath', payload: { path: selectedPath } })}
                        className="rounded-md border border-slate-300 px-2 py-1 text-xs hover:bg-slate-50"
                        disabled={!selectedPath}
                      >
                        Копировать путь
                      </button>
                      <button
                        type="button"
                        onClick={() => {
                          if (!host || selectedForDelete.length === 0) return;
                          postToHost({ type: 'host.content.delete', payload: { paths: selectedForDelete } });
                        }}
                        className="rounded-md border border-red-200 px-2.5 py-1 text-xs text-red-600 hover:bg-red-50"
                        disabled={!host || selectedForDelete.length === 0}
                      >
                        Удалить выбранные
                      </button>
                    </div>
                  </div>
                  <p className="text-sm text-slate-600">{statusText}</p>
                  <p className="truncate text-xs text-slate-500">{currentFilePath || 'Текущий файл не выбран'}</p>
                  <div>
                    <div className="mb-1 flex justify-between text-xs text-slate-500">
                      <span>Прогресс</span>
                      <span>
                        {processedFilesCount}/{progressMax}
                      </span>
                    </div>
                    <motion.div className="h-2 rounded-full bg-slate-200" initial={false}>
                      <motion.div
                        className="h-2 rounded-full bg-sky-500"
                        animate={{ width: `${Math.min(100, (progressVal / progressMax) * 100)}%` }}
                        transition={{ type: 'spring', stiffness: 110, damping: 24 }}
                      />
                    </motion.div>
                  </div>
                </div>
              </section>

              <section className="flex min-h-0 h-full flex-col rounded-lg border border-slate-200 bg-white p-3">
                <h2 className="text-sm font-semibold">Предпросмотр</h2>
                <div className="relative mt-2 min-h-0 flex-1 overflow-auto rounded-md border border-slate-200 bg-white p-3 text-sm leading-relaxed">
                  {!selectedPath && !isPreviewLoading ? (
                    <p className="text-slate-500">Выберите файл для предпросмотра.</p>
                  ) : (
                    <>
                      {previewTitle ? <p className="font-medium">{previewTitle}</p> : null}
                      {selectedPath ? (
                        <p className="mt-1 break-all text-xs text-slate-500">{selectedPath}</p>
                      ) : null}
                      <PreviewBody text={webPreviewPlainText} keywords={webPreviewKeywords} />
                    </>
                  )}

                  <AnimatePresence>
                    {isPreviewLoading ? (
                      <motion.div
                        initial={{ opacity: 0 }}
                        animate={{ opacity: 1 }}
                        exit={{ opacity: 0 }}
                        className="absolute inset-0 flex flex-col items-center justify-center bg-white/80"
                      >
                        <motion.div
                          className="h-8 w-8 rounded-full border-2 border-slate-200 border-t-sky-500"
                          animate={{ rotate: 360 }}
                          transition={{ repeat: Infinity, duration: 0.8, ease: 'linear' }}
                        />
                        <p className="mt-3 max-w-[280px] text-center text-xs text-slate-600">{previewLoadingMessage}</p>
                      </motion.div>
                    ) : null}
                  </AnimatePresence>
                </div>
                <p className="mt-2 truncate text-xs text-slate-500">{selectedFile?.statusLabel ?? (selectedPath ? 'Загрузка…' : 'Нет файла')}</p>
              </section>
            </motion.section>
          ) : (
            <motion.section
              key="index"
              initial={false}
              animate={{ opacity: 1 }}
              transition={{ duration: 0.12 }}
              className="grid h-full min-h-0 grid-rows-[auto_auto_minmax(0,1fr)] gap-3"
            >
              <div className="rounded-lg border border-slate-200 bg-white p-3">
                <div className="flex flex-wrap items-center gap-2">
                  {indexRoots.map((root) => (
                    <label key={root.id} className="flex items-center gap-2 rounded-full border border-slate-300 px-3 py-1.5 text-sm">
                      <input
                        type="checkbox"
                        checked={root.isChecked}
                        onChange={(e) =>
                          host &&
                          postToHost({
                            type: 'host.index.setRootChecked',
                            payload: { path: root.id, checked: e.target.checked }
                          })
                        }
                      />
                      {root.displayName}
                      {root.isCustom ? (
                        <button
                          type="button"
                          onClick={() => host && postToHost({ type: 'host.index.removeRoot', payload: { path: root.id } })}
                          className="ml-1 text-slate-400 hover:text-red-500"
                        >
                          ×
                        </button>
                      ) : null}
                    </label>
                  ))}
                  <button
                    type="button"
                    onClick={() => host && postToHost({ type: 'host.index.pickFolder' })}
                    className="rounded-md border border-slate-300 px-3 py-1.5 text-sm hover:bg-slate-50"
                  >
                    + Папка
                  </button>
                </div>
              </div>

              <div className="rounded-lg border border-slate-200 bg-white p-3">
                <div className="flex items-center gap-3">
                  <input
                    value={indexSearchText}
                    onChange={(e) => onIndexSearchChange(e.target.value)}
                    className="h-10 w-full rounded-md border border-slate-300 px-3 text-sm"
                    placeholder="Введите текст для быстрого поиска"
                  />
                  <span className="whitespace-nowrap text-sm text-slate-500">
                    Найдено: {host ? visibleIndexCount : indexResults.length}
                  </span>
                  {indexCapped ? (
                    <span className="text-xs text-amber-700">Показано частично ({indexTotal})</span>
                  ) : null}
                  <button
                    type="button"
                    onClick={() => host && postToHost({ type: 'host.index.loadNtfs' })}
                    disabled={!host || isIndexing}
                    className="h-10 whitespace-nowrap rounded-md bg-sky-600 px-4 text-sm font-medium text-white hover:bg-sky-700 disabled:opacity-60"
                  >
                    {isIndexing ? 'Индексируется...' : 'Индексировать'}
                  </button>
                </div>
              </div>

              <div className="min-h-0 overflow-auto rounded-lg border border-slate-200 bg-white">
                {indexResults.length ? (
                  <table className="w-full min-w-[1000px] text-sm">
                    <thead className="sticky top-0 bg-slate-50 text-slate-600">
                      <tr>
                        <th className="w-10 p-2 text-left"> </th>
                        <th className="p-2 text-left">Имя файла</th>
                        <th className="p-2 text-left">Путь</th>
                        <th className="w-28 p-2 text-left">Размер</th>
                        <th className="w-40 p-2 text-left">Изменен</th>
                        <th className="w-36 p-2 text-left">Расположение</th>
                        <th className="w-44 p-2 text-left">Действия</th>
                      </tr>
                    </thead>
                    <tbody>
                      {indexResults.map((row) => (
                        <tr
                          key={row.id}
                          className="border-t border-slate-100 hover:bg-slate-50"
                          onDoubleClick={() => host && postToHost({ type: 'host.index.openFile', payload: { path: row.path } })}
                        >
                          <td className="p-2 text-slate-400">●</td>
                          <td className="p-2">{row.name}</td>
                          <td className="truncate p-2" title={row.path}>
                            {row.path}
                          </td>
                          <td className="p-2">{formatBytes(row.size)}</td>
                          <td className="p-2">{formatDate(row.dateModified)}</td>
                          <td className="p-2">{row.location}</td>
                          <td className="p-2">
                            <div className="flex flex-wrap gap-1">
                              <button
                                type="button"
                                className="rounded border border-slate-200 px-1.5 py-0.5 text-[11px] hover:bg-slate-100"
                                onClick={(e) => {
                                  e.stopPropagation();
                                  host && postToHost({ type: 'host.index.openFile', payload: { path: row.path } });
                                }}
                              >
                                Файл
                              </button>
                              <button
                                type="button"
                                className="rounded border border-slate-200 px-1.5 py-0.5 text-[11px] hover:bg-slate-100"
                                onClick={(e) => {
                                  e.stopPropagation();
                                  host && postToHost({ type: 'host.index.openFolder', payload: { path: row.path } });
                                }}
                              >
                                Папка
                              </button>
                              <button
                                type="button"
                                className="rounded border border-red-100 px-1.5 py-0.5 text-[11px] text-red-600 hover:bg-red-50"
                                onClick={(e) => {
                                  e.stopPropagation();
                                  host && postToHost({ type: 'host.index.delete', payload: { path: row.path } });
                                }}
                              >
                                Удалить
                              </button>
                            </div>
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                ) : (
                  <div className="flex h-full min-h-72 items-center justify-center px-8 text-center text-slate-400">
                    Пока нет результатов. Нажмите кнопку «Индексировать», чтобы построить индекс выбранных дисков.
                  </div>
                )}
              </div>
            </motion.section>
          )}
        </div>
      </main>

      <AnimatePresence>
        {isDeleteOverlayVisible ? (
          <motion.div
            initial={{ opacity: 0 }}
            animate={{ opacity: 1 }}
            exit={{ opacity: 0 }}
            className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/20"
          >
            <motion.div
              initial={{ y: 10, opacity: 0 }}
              animate={{ y: 0, opacity: 1 }}
              exit={{ y: 10, opacity: 0 }}
              className="w-[360px] rounded-lg border border-slate-200 bg-white p-4"
            >
              <div className="h-2 rounded-full bg-slate-200">
                <motion.div
                  className="h-2 rounded-full bg-sky-500"
                  animate={{ width: `${deleteProgressMaximum ? (deleteProgressCurrent / deleteProgressMaximum) * 100 : 0}%` }}
                />
              </div>
              <p className="mt-3 text-center text-sm font-medium">Удаление файлов...</p>
              <p className="mt-2 text-center text-sm text-slate-600">
                {deleteProgressCurrent}/{deleteProgressMaximum}
              </p>
              <p className="mt-1 text-center text-xs text-slate-500">{currentDeletionStatus}</p>
            </motion.div>
          </motion.div>
        ) : null}
      </AnimatePresence>
    </div>
  );
}

function PreviewBody({ text, keywords }: { text: string; keywords: string[] }) {
  if (!text) return <p className="mt-3 text-slate-500">Нет данных предпросмотра.</p>;
  const lower = text.toLowerCase();
  const parts: ReactNode[] = [];
  let i = 0;
  const marks = keywords.filter(Boolean).sort((a, b) => b.length - a.length);
  let partKey = 0;
  while (i < text.length) {
    let next = -1;
    let kw = '';
    for (const k of marks) {
      const idx = lower.indexOf(k.toLowerCase(), i);
      if (idx >= 0 && (next < 0 || idx < next)) {
        next = idx;
        kw = text.substring(idx, idx + k.length);
      }
    }
    if (next < 0) {
      parts.push(text.slice(i));
      break;
    }
    if (next > i) parts.push(text.slice(i, next));
    partKey += 1;
    parts.push(
      <mark key={`h-${partKey}-${next}`} className="bg-amber-200">
        {kw}
      </mark>
    );
    i = next + kw.length;
  }
  return <p className="mt-3 whitespace-pre-wrap break-words text-slate-800">{parts}</p>;
}
