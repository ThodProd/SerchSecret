# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

**SecretSearch** (СканСекретки) — WPF desktop application for scanning local drives and directories to find documents containing classified/restricted markings (Russian security classification labels like "Секретно", "ДСП", "Совершенно секретно", etc.). It extracts text from PDF, Word (.doc/.docx), Excel, RTF files and archives (ZIP/RAR), then keyword-matches against user-selected or custom patterns.

## Build & Run

```bash
# Build (Debug, win-x64)
dotnet build SecretSearch/SecretSearch.csproj

# Build (Release, win-x64)
dotnet build SecretSearch/SecretSearch.csproj -c Release

# Publish self-contained single-file exe
dotnet publish SecretSearch/SecretSearch.csproj -c Release

# For 32-bit Windows
dotnet publish SecretSearch/SecretSearch.csproj -c Release -r win-x86
```

Target: .NET 8.0 WPF, `win-x64` by default. Self-contained single-file publish is configured in csproj.

No solution file — build directly via the `.csproj`. No test project exists.

## Architecture

Single-project WPF app under `SecretSearch/`. All UI is code-behind (no MVVM framework).

### Windows
- **MainWindow** — primary UI: folder selection, file type/keyword checkboxes, DataGrid results, RichTextBox preview panel. Orchestrates scanning and manages results via `ObservableCollection<FoundFileEntry>`.
- **DeleteWindow** — modal dialog for choosing delete mode (list-only, permanent, secure-overwrite).
- **BackupManagerWindow** — modal for loading/resuming saved scan sessions.

### Services (`Services/`)
- **DocumentSearchService** — core scanning engine. Two-phase approach: counts candidate files, then processes them via producer-consumer (`BlockingCollection`) with `Environment.ProcessorCount` parallel workers. Handles archives by extracting to temp dir and scanning inner documents.
- **DocumentTextExtractor** — text extraction from all supported formats. PDF via PdfPig, DOCX via OpenXml, Excel via NPOI, RTF via WPF FlowDocument. Legacy `.doc` uses a multi-strategy chain: heuristic byte extraction → Word COM automation (dedicated STA thread) → LibreOffice headless conversion. Also builds highlighted FlowDocument for preview.
- **DocumentPreviewReader** — async preview for txt/docx/doc files. LibreOffice → Word COM → byte heuristic fallback chain for `.doc`.
- **SecureDelete** — multi-pass random overwrite before deletion (anti-recovery).
- **BackupStorage** — JSON serialization of scan sessions to `Data/Backups/` next to the exe.
- **ArchivePathUtil** — normalizes inner archive entry paths for consistent matching.

### Models (`Models/`)
- **FoundFileEntry** — single search result row (path, matched keywords, archive info, size).
- **BackupSessionModels** — `BackupSession`, `SearchOptionsSnapshot`, `ScanCheckpoint` for save/resume.

## Key Design Details

- **Language**: all UI strings, comments, and variable semantics are in Russian.
- **Word COM threading**: two dedicated STA background threads (`WordComStaThread`, `WordComThread`) process `.doc` files sequentially through `BlockingCollection` queues to avoid COM threading issues.
- **Preview system**: debounced (80ms for most files, 280ms for .doc), uses `SemaphoreSlim` to serialize preview loads, cached per `FilePath`.
- **Archive scanning**: files inside ZIP/RAR are extracted to temp directory, scanned, then cleaned up. ZIP uses `System.IO.Compression` first, falls back to SharpCompress. Inner file paths use `::` separator (e.g., `archive.zip::folder/file.docx`).
- **Scan resume**: interrupted scans save a `ScanCheckpoint` (last root path, last file path). Resume skips already-processed files.
- **Top region detection**: `MatchInTopRegion` flag marks files where keyword appears in the first ~12% of text (highlighted differently in DataGrid with pink background).
- **Result row colors**: pink = match in top region, yellow = archive summary row, purple = file inside archive.
- **Crash logging**: writes to `Data/crash.log` next to the exe.

## NuGet Dependencies

- `DocumentFormat.OpenXml` 3.5.1 — DOCX/XLSX reading
- `NPOI` 2.5.6 — Excel (.xls/.xlsx) extraction
- `UglyToad.PdfPig` 1.7.0-custom-5 — PDF text extraction (custom build)
- `SharpCompress` 0.47.3 — RAR and fallback ZIP handling
- `System.Text.Encoding.CodePages` 8.0.0 — Windows-1251/866 codepage support for legacy .doc
