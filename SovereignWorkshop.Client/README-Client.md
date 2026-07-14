# Sovereign Workshop Client

React + TypeScript frontend for Sovereign Workshop -- an IDE-like interface for AI-assisted development with real-time chat, in-browser code editing, terminal access, and Git source control.

## Quick Start

```bash
npm install
npm run dev        # dev server on :5173, proxies API to backend on :5275
npm run build      # type-check + production build
npm run preview    # serve production build locally
```

Set `VITE_API_BASE_URL` to override the backend target (default: `http://127.0.0.1:5275`).

## Architecture

### Layout Shell

The app is a single-page application with a three-column layout:

```
┌───────────┬──────────────┬──────────────────────────────────────┐
│ Activity  │   Sidebar    │           Main Content               │
│   Bar     │  (resizable) │                                      │
│           │              │                                      │
│ Chat      │ ControlPanel │  Chat / Editor / Kanban / etc.       │
│ Tasks     │  /           │                                      │
│ Dashboard │  FileExplorer│                                      │
│ Diagnostics│             │                                      │
│ Editor    │              │                                      │
│           │              │  └──────────────────────────────────┘
│  collapse │              │       TerminalPanel (overlay)        │
└───────────┴──────────────┴──────────────────────────────────────┘
```

- **ActivityBar** -- icon rail for switching views
- **ThreeColumnLayout** -- resizable sidebar + main area with drag splitter
- **TerminalPanel** -- resizable overlay docked to bottom-right

### View System

`MainPage` uses a view registry to swap sidebar and main content based on `activeView` from `uiStore`:

| View        | Sidebar          | Main Content      |
|-------------|------------------|-------------------|
| `chat`      | ControlPanel     | Chat              |
| `tasks`     | TaskFilters      | KanbanBoard       |
| `dashboard` | (stub)           | DashboardPage     |
| `diagnostics`| (stub)          | DiagnosticsPage   |
| `editor`    | FileExplorer     | EditorLayout      |

### Component Structure

```
components/
├── ActivityBar.tsx            -- view switcher icon rail
├── ControlPanel.tsx           -- settings sidebar (agent, model, tools, collections)
├── ThreeColumnLayout.tsx      -- resizable two-column layout with drag splitter
│
├── chat/                      -- LLM chat & session management
│   ├── Chat.tsx               -- main orchestrator: SignalR init, send/stream, optimistic UI
│   ├── ChatHeader.tsx         -- session name + sending indicator
│   ├── ChatWindow.tsx         -- scrollable message list
│   ├── MessageInput.tsx       -- textarea with attachments, emoji, drag-and-drop
│   ├── MessageBubble.tsx      -- individual message with markdown, tool display, edit/delete
│   ├── ThinkBubble.tsx        -- collapsible reasoning/thinking content
│   ├── SessionList.tsx        -- session drawer: load, rename, delete
│   ├── CommitPlanNotification.tsx  -- toast for AI commit plan results
│   ├── Live2DAvatar.tsx       -- Live2D character with TTS lip-sync
│   ├── CollectionManagerModal.tsx  -- link/unlink ChromaDB collections
│   └── SystemInstructionsModal.tsx -- edit custom system instructions
│
├── kanban/                    -- task management board
│   ├── KanbanBoard.tsx        -- dnd-kit drag-and-drop board with columns
│   ├── TaskCard.tsx           -- priority-colored card with labels
│   └── TaskModal.tsx          -- create/edit task form
│
├── editor/                    -- in-browser code editing
│   ├── EditorLayout.tsx       -- tab bar + editor surface router
│   ├── MonacoEditor.tsx       -- Monaco editor with LSP, VFS, dirty tracking
│   ├── MonacoDiffEditor.tsx   -- git diff viewer (original vs modified)
│   ├── ConflictDiffEditor.tsx -- merge conflict resolver (ours vs theirs)
│   ├── TabBar.tsx             -- file tabs with dirty indicators, save-on-close
│   └── FileExplorer.tsx       -- file tree with create/rename/delete, context menu
│
├── terminal/                  -- remote terminal
│   ├── TerminalPanel.tsx      -- resizable panel with drag handle
│   └── XtermTerminal.tsx      -- xterm.js with SignalR backend, tab completion, history
│
└── sourcecontrol/             -- Git operations
    ├── SourceControl.tsx      -- staged changes, commit, push/pull, merge/rebase
    ├── BranchSelector.tsx     -- branch dropdown: checkout, create, merge, rebase, delete
    └── CommitHistory.tsx      -- git log with expandable commit details
```

### State Management (Zustand)

| Store              | Purpose                                              |
|--------------------|------------------------------------------------------|
| `chatStore`        | messages, session ID, sending state, optimistic updates |
| `settingsStore`    | agent config, model params, tool categories, TTS     |
| `uiStore`          | active view, sidebar collapse/width                  |
| `taskStore`        | kanban tasks, filters, projects, drag state          |
| `editorStore`      | file tree, open tabs, dirty state, workspace root    |
| `terminalStore`    | terminal open/closed, width, notifications           |
| `notificationStore`| commit plan toast results                            |

### Services

| Service        | Purpose                                                    |
|----------------|------------------------------------------------------------|
| `hub.ts`       | SignalR connection for chat: message events, streaming, TTS |
| `terminalHub.ts` | SignalR connection for terminal I/O and tab completion   |
| `editorHub.ts` | SignalR connection for file system change notifications    |
| `api.ts`       | REST calls: sessions, messages, collections, settings      |
| `gitApi.ts`    | REST calls: status, commit, push/pull, branches, log, diff |
| `lspManager.ts`| Monaco LSP initialization (Codingame vscode-ws-jsonrpc)    |
| `modelCache.ts`| Monaco text model cache: view state, VFS sync, dirty tracking |

### Backend Communication

- **REST** (`/api`) -- axios calls proxied through Vite dev server to `SovereignWorkshop.Server`
- **SignalR** (`/hubs`) -- three separate hub connections:
  - **ChatHub**: message add/update/delete, streaming tokens, thinking tokens, TTS audio, task updates
  - **TerminalHub**: terminal I/O, tab completion, session grouping
  - **EditorHub**: file change notifications from disk

## Key Patterns

### Optimistic Chat

User messages are added to UI immediately with a client-generated ID. The server assigns a real ID via SignalR `MessageAdded`, which patches the optimistic message in-place.

### Streaming with Buffering

Streaming tokens are batched at 16ms intervals to reduce re-renders. A transient "stream-active" placeholder bubble accumulates content until the final `AssistantMessageAdded` event replaces it with the authoritative DTO.

### Monaco VFS

Files are loaded into Monaco's virtual file system via `modelCache`. Tab switching saves/restores scroll view state. Ctrl+S saves to backend; Ctrl+Shift+S saves all dirty files. Unsaved changes trigger a confirmation dialog on tab close.

### Terminal Line Editing

xterm.js renders the terminal but all line editing (cursor movement, history, completion, word deletion) is handled locally via `onKey` interception and manual redraw, then sent to the backend via SignalR.

## Building

Production build runs `tsc -b` (type-check) then `vite build`. The build is configured with 8GB heap (`--max-old-space-size=8192`) due to Monaco's bundle size. Chunk splitting is available but currently commented out in `vite.config.ts`.

The Dockerfile builds an nginx image serving the static output.
