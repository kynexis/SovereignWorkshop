import React, { useMemo } from 'react';
import { MonacoEditorReactComp } from '@typefox/monaco-editor-react';
import { configureDefaultWorkerFactory } from 'monaco-languageclient/workerFactory';
import type { MonacoVscodeApiConfig } from 'monaco-languageclient/vscodeApiWrapper';
import type { LanguageClientConfig } from 'monaco-languageclient/lcwrapper';
import type { EditorAppConfig } from 'monaco-languageclient/editorApp';
import '@codingame/monaco-vscode-csharp-default-extension';
import '@codingame/monaco-vscode-theme-defaults-default-extension';

const defaultCsharp = `using System;

namespace MyApp
{
    class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("Hello from SovereignWorkshop!");
        }
    }
}
`;

export const MonacoEditor: React.FC = () => {
    const wsProtocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const wsUrl = `${wsProtocol}//${window.location.host}/lsp/csharp`;

    const vscodeApiConfig: MonacoVscodeApiConfig = useMemo(() => ({
        $type: 'extended',
        viewsConfig: {
            $type: 'EditorService',
        },
        userConfiguration: {
            json: JSON.stringify({
                // Using the built-in, fully supported VS Code dark theme
                'workbench.colorTheme': 'Default Dark Modern',
                'editor.wordBasedSuggestions': 'off',
            }),
        },
        monacoWorkerFactory: configureDefaultWorkerFactory,
    }), []);

    const editorAppConfig: EditorAppConfig = useMemo(() => ({
        codeResources: {
            modified: {
                text: defaultCsharp,
                uri: 'file:///home/founder/SovereignKingdom/SovereignWorkshop/SovereignWorkshop.Server/Program.cs',
                enforceLanguageId: 'csharp',
            },
        },
        useDiffEditor: false,
    }), []);

    const languageClientConfig: LanguageClientConfig = useMemo(() => ({
        languageId: 'csharp',
        connection: {
            options: {
                $type: 'WebSocketUrl',
                url: wsUrl,
            },
        },
        clientOptions: {
            documentSelector: [{ language: 'csharp' }],
        },
    }), [wsUrl]);

    return (
        <div style={{ height: '100%', width: '100%' }}>
            <MonacoEditorReactComp
                vscodeApiConfig={vscodeApiConfig}
                editorAppConfig={editorAppConfig}
                languageClientConfig={languageClientConfig}
                style={{ height: '100%', width: '100%' }}
            />
        </div>
    );
};