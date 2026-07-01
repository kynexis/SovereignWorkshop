import { LanguageClientManager } from 'monaco-languageclient/lcwrapper';
import type { LanguageClientConfigs } from 'monaco-languageclient/lcwrapper';
import { MonacoVscodeApiWrapper } from 'monaco-languageclient/vscodeApiWrapper';
import { configureDefaultWorkerFactory } from 'monaco-languageclient/workerFactory';
import { defineRiderTheme } from '../themes/riderTheme';
import '@codingame/monaco-vscode-standalone-languages';
import * as monaco from 'monaco-editor';

// Instantiate the global VS Code API Wrapper at the module level
export const lspManager = new LanguageClientManager();

export const apiWrapper = new MonacoVscodeApiWrapper({
    $type: 'classic',
    viewsConfig: {
        $type: 'EditorService',
    },
    userConfiguration: {
        json: JSON.stringify({
            'editor.wordBasedSuggestions': 'off',
            'editor.semanticHighlighting.enabled': true,
        }),
    },
    monacoWorkerFactory: configureDefaultWorkerFactory,
});

let isInitializing = false;

export const startLspServices = async (workspaceRoot?: string) => {
    if (isInitializing || lspManager.isStarted()) return;
    isInitializing = true;

    try {
        // 1. Start the wrapper
        await apiWrapper.start();

        // 2. Define and apply the theme natively AFTER start
        defineRiderTheme();
        monaco.editor.setTheme('islands-dark');
        // Note: If you want to use the native Monaco dark theme instead, 
        // you can change 'islands-dark' to 'vs-dark'.

        const wsProtocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
        const host = window.location.host;
        const qs = workspaceRoot ? `?workspace=${encodeURIComponent(workspaceRoot)}` : '';

        // Simplified Document Selectors for Classic Mode
        const configs: LanguageClientConfigs = {
            configs: {
                csharp: {
                    languageId: 'csharp',
                    connection: { options: { $type: 'WebSocketUrl', url: `${wsProtocol}//${host}/lsp/csharp${qs}` } },
                    clientOptions: { documentSelector: ['csharp'] },
                },
                typescript: {
                    languageId: 'typescript',
                    connection: { options: { $type: 'WebSocketUrl', url: `${wsProtocol}//${host}/lsp/typescript${qs}` } },
                    clientOptions: {
                        documentSelector: ['typescript', 'typescriptreact', 'javascript', 'javascriptreact'],
                        initializationOptions: { hostInfo: 'monaco' },
                    },
                },
                json: {
                    languageId: 'json',
                    connection: { options: { $type: 'WebSocketUrl', url: `${wsProtocol}//${host}/lsp/json${qs}` } },
                    clientOptions: {
                        documentSelector: ['json'],
                        initializationOptions: { provideFormatter: true, schemas: [] },
                    },
                },
                html: {
                    languageId: 'html',
                    connection: { options: { $type: 'WebSocketUrl', url: `${wsProtocol}//${host}/lsp/html${qs}` } },
                    clientOptions: {
                        documentSelector: ['html'],
                        initializationOptions: {
                            provideFormatter: true,
                            embeddedLanguages: { javascript: true, css: true },
                            format: { indentHandlebars: false },
                        },
                    },
                },
                css: {
                    languageId: 'css',
                    connection: { options: { $type: 'WebSocketUrl', url: `${wsProtocol}//${host}/lsp/css${qs}` } },
                    clientOptions: {
                        documentSelector: ['css', 'scss', 'less'],
                        initializationOptions: { provideFormatter: true, validate: true, lint: { vendor: true } },
                    },
                }
            }
        };

        lspManager.setConfigs(configs);
        await lspManager.start();
        console.log('[LSPManager] Started successfully in Classic Mode');
    } catch (err) {
        console.error('[LSPManager] Failed to start:', err);
    } finally {
        isInitializing = false;
    }
};
