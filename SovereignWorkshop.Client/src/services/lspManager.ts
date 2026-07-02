// src/services/lspManager.ts
import 'vscode/localExtensionHost';
import { LanguageClientManager } from 'monaco-languageclient/lcwrapper';
import type { LanguageClientConfigs } from 'monaco-languageclient/lcwrapper';
import { MonacoVscodeApiWrapper } from 'monaco-languageclient/vscodeApiWrapper';
import { configureDefaultWorkerFactory } from 'monaco-languageclient/workerFactory';
import { defineRiderTheme } from '../themes/riderTheme';
import '@codingame/monaco-vscode-standalone-languages';
import * as monaco from 'monaco-editor';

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
    advanced: {
        enforceSemanticHighlighting: true
    }
});

let isInitializing = false;

export const startLspServices = async (workspaceRoot?: string) => {
    if (isInitializing || lspManager.isStarted()) return;
    isInitializing = true;

    try {
        await apiWrapper.start();
        
        defineRiderTheme();
        monaco.editor.setTheme('islands-dark');

        const wsProtocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
        const host = window.location.host;
        const qs = workspaceRoot ? `?workspace=${encodeURIComponent(workspaceRoot)}` : '';

        const configs: LanguageClientConfigs = {
            configs: {
                csharp: {
                    languageId: 'csharp',
                    connection: { options: { $type: 'WebSocketUrl', url: `${wsProtocol}//${host}/lsp/csharp${qs}` } },
                    clientOptions: { 
                        documentSelector: [{ scheme: 'file', language: 'csharp' }] 
                    },
                },
                typescript: {
                    languageId: 'typescript',
                    connection: { options: { $type: 'WebSocketUrl', url: `${wsProtocol}//${host}/lsp/typescript${qs}` } },
                    clientOptions: {
                        // Includes wildcard patterns to guarantee VFS matching
                        documentSelector: [
                            { scheme: 'file', language: 'typescript' },
                            { scheme: 'file', language: 'typescriptreact' },
                            { scheme: 'file', language: 'javascript' },
                            { scheme: 'file', language: 'javascriptreact' },
                            { scheme: 'file', pattern: '**/*.{ts,tsx,js,jsx}' }
                        ],
                        initializationOptions: { hostInfo: 'monaco' },
                    },
                },
                json: {
                    languageId: 'json',
                    connection: { options: { $type: 'WebSocketUrl', url: `${wsProtocol}//${host}/lsp/json${qs}` } },
                    clientOptions: {
                        documentSelector: [
                            { scheme: 'file', language: 'json' },
                            { scheme: 'file', pattern: '**/*.json' }
                        ],
                        initializationOptions: { provideFormatter: true, schemas: [] },
                    },
                },
                html: {
                    languageId: 'html',
                    connection: { options: { $type: 'WebSocketUrl', url: `${wsProtocol}//${host}/lsp/html${qs}` } },
                    clientOptions: {
                        documentSelector: [
                            { scheme: 'file', language: 'html' },
                            { scheme: 'file', pattern: '**/*.html' }
                        ],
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
                        documentSelector: [
                            { scheme: 'file', language: 'css' },
                            { scheme: 'file', language: 'scss' },
                            { scheme: 'file', language: 'less' },
                            { scheme: 'file', pattern: '**/*.{css,scss,less}' }
                        ],
                        initializationOptions: { provideFormatter: true, validate: true, lint: { vendor: true } },
                    },
                }
            }
        };

        lspManager.setConfigs(configs);
        await lspManager.start();

        // Eagerly start all language clients.
        const wrapperKeys = Object.keys(configs.configs);
        for (const key of wrapperKeys) {
            try {
                const wrapper = lspManager.getLanguageClientWrapper(key);
                if (wrapper) {
                    // Fire and forget start to initialize connections in the background
                    wrapper.start().catch(err => {
                        console.warn(`[LSPManager] Eager start failed for ${key}, it may start lazily later:`, err);
                    });
                }
            } catch (err) {
                console.warn(`[LSPManager] Could not eagerly start wrapper ${key}:`, err);
            }
        }

        console.log('[LSPManager] Started successfully in Classic Mode');
    } catch (err) {
        console.error('[LSPManager] Failed to start:', err);
    } finally {
        isInitializing = false;
    }
};