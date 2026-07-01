import { LanguageClientManager } from 'monaco-languageclient/lcwrapper';
import type { LanguageClientConfigs } from 'monaco-languageclient/lcwrapper';

export const lspManager = new LanguageClientManager();

export const startLspServices = async () => {
    const wsProtocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const host = window.location.host;

    const configs: LanguageClientConfigs = {
        configs: {
            csharp: {
                languageId: 'csharp',
                connection: {
                    options: {
                        $type: 'WebSocketUrl',
                        url: `${wsProtocol}//${host}/lsp/csharp`,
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
                        url: `${wsProtocol}//${host}/lsp/typescript`,
                    },
                },
                clientOptions: {
                    documentSelector: [
                        { language: 'typescript' },
                        { language: 'typescriptreact' },
                        { language: 'javascript' },
                        { language: 'javascriptreact' }
                    ],
                },
            },
            json: {
                languageId: 'json',
                connection: {
                    options: {
                        $type: 'WebSocketUrl',
                        url: `${wsProtocol}//${host}/lsp/json`,
                    },
                },
                clientOptions: {
                    documentSelector: [{ language: 'json' }],
                },
            },
            html: {
                languageId: 'html',
                connection: {
                    options: {
                        $type: 'WebSocketUrl',
                        url: `${wsProtocol}//${host}/lsp/html`,
                    },
                },
                clientOptions: {
                    documentSelector: [{ language: 'html' }],
                },
            },
            css: {
                languageId: 'css',
                connection: {
                    options: {
                        $type: 'WebSocketUrl',
                        url: `${wsProtocol}//${host}/lsp/css`,
                    },
                },
                clientOptions: {
                    documentSelector: [{ language: 'css' }],
                },
            }
        }
    };

    try {
        // 1. Synchronously load the configurations
        lspManager.setConfigs(configs);

        // 2. Asynchronously start all wrappers
        await lspManager.start();

        console.log('[LSPManager] All language services initialized globally.');
    } catch (err) {
        console.error('[LSPManager] Failed to start LSP services:', err);
    }
};