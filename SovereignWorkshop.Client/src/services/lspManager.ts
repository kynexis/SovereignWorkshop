import { LanguageClientManager } from 'monaco-languageclient/lcwrapper';
import type { LanguageClientConfigs } from 'monaco-languageclient/lcwrapper';
import { MonacoVscodeApiWrapper } from 'monaco-languageclient/vscodeApiWrapper';
import { configureDefaultWorkerFactory } from 'monaco-languageclient/workerFactory';

// Register language grammars/basics prior to starting the VS Code API Wrapper
import '@codingame/monaco-vscode-csharp-default-extension';
import '@codingame/monaco-vscode-typescript-basics-default-extension';
import '@codingame/monaco-vscode-javascript-default-extension';
import '@codingame/monaco-vscode-json-default-extension';
import '@codingame/monaco-vscode-html-default-extension';
import '@codingame/monaco-vscode-css-default-extension';
import '@codingame/monaco-vscode-theme-defaults-default-extension';

export const lspManager = new LanguageClientManager();

// Instantiate the global VS Code API Wrapper at the module level
export const apiWrapper = new MonacoVscodeApiWrapper({
    $type: 'extended',
    viewsConfig: {
        $type: 'EditorService',
    },
    userConfiguration: {
        json: JSON.stringify({
            'workbench.colorTheme': 'Default Dark Modern',
            'editor.wordBasedSuggestions': 'off',
            // Disable background worker tokenization to run TextMate on the main thread
            // bypassing Vite's silent background worker resolution issues.
            'editor.experimental.asyncTokenization': false,
        }),
    },
    monacoWorkerFactory: configureDefaultWorkerFactory,
});

// Guard flag to prevent duplicate initialization during React StrictMode remounts
let isInitializing = false;

export const startLspServices = async (workspaceRoot?: string) => {
    if (isInitializing || lspManager.isStarted()) {
        console.log('[LSPManager] LSP services are already started or initializing.');
        return;
    }
    isInitializing = true;

    try {
        // 1. Initialize the global VS Code environment first
        console.log('[LSPManager] Starting global MonacoVscodeApiWrapper...');
        await apiWrapper.start();
        console.log('[LSPManager] MonacoVscodeApiWrapper started successfully.');

        // 2. Set up and start the LSP clients
        const wsProtocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
        const host = window.location.host;
        const qs = workspaceRoot ? `?workspace=${encodeURIComponent(workspaceRoot)}` : '';

        const configs: LanguageClientConfigs = {
            configs: {
                csharp: {
                    languageId: 'csharp',
                    connection: {
                        options: {
                            $type: 'WebSocketUrl',
                            url: `${wsProtocol}//${host}/lsp/csharp${qs}`,
                        },
                    },
                    clientOptions: {
                        documentSelector: [{ language: 'csharp' }],
                    },
                },
                typescript: {
                    languageId: 'typescript',
                    connection: {
                        options: {
                            $type: 'WebSocketUrl',
                            url: `${wsProtocol}//${host}/lsp/typescript${qs}`,
                        },
                    },
                    clientOptions: {
                        documentSelector: [
                            { language: 'typescript' },
                            { language: 'typescriptreact' },
                            { language: 'javascript' },
                            { language: 'javascriptreact' }
                        ],
                        initializationOptions: {
                            tsserver: {
                                path: 'tsserver',
                            },
                            hostInfo: 'monaco',
                        },
                    },
                },
                json: {
                    languageId: 'json',
                    connection: {
                        options: {
                            $type: 'WebSocketUrl',
                            url: `${wsProtocol}//${host}/lsp/json${qs}`,
                        },
                    },
                    clientOptions: {
                        documentSelector: [{ language: 'json' }],
                        initializationOptions: {
                            provideFormatter: true,
                            schemas: [],
                        },
                    },
                },
                html: {
                    languageId: 'html',
                    connection: {
                        options: {
                            $type: 'WebSocketUrl',
                            url: `${wsProtocol}//${host}/lsp/html${qs}`,
                        },
                    },
                    clientOptions: {
                        documentSelector: [{ language: 'html' }],
                        initializationOptions: {
                            provideFormatter: true,
                            embeddedLanguages: {
                                javascript: true,
                                css: true,
                            },
                            format: {
                                indentHandlebars: false,
                            },
                        },
                    },
                },
                css: {
                    languageId: 'css',
                    connection: {
                        options: {
                            $type: 'WebSocketUrl',
                            url: `${wsProtocol}//${host}/lsp/css${qs}`,
                        },
                    },
                    clientOptions: {
                        documentSelector: [
                            { language: 'css' },
                            { language: 'scss' },
                            { language: 'less' }
                        ],
                        initializationOptions: {
                            provideFormatter: true,
                            validate: true,
                            lint: {
                                vendor: true,
                            },
                        },
                    },
                }
            }
        };

        lspManager.setConfigs(configs);
        await lspManager.start();
        console.log('[LSPManager] All language services initialized globally.');
    } catch (err) {
        console.error('[LSPManager] Failed to start LSP services:', err);
    } finally {
        isInitializing = false;
    }
};