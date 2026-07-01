import * as monaco from '@codingame/monaco-vscode-editor-api';

export const defineRiderTheme = () => {
    monaco.editor.defineTheme('islands-dark', {
        base: 'vs-dark', // Inherit defaults so you don't have to define every single token
        inherit: true,
        rules: [
            // Map your core syntax colors here based on your islands-dark.json
            { token: 'keyword', foreground: '6CB6FF' },
            { token: 'string', foreground: 'A5C261' },
            { token: 'number', foreground: '6897BB' },
            { token: 'type', foreground: 'CC7832' },
            { token: 'comment', foreground: '808080', fontStyle: 'italic' },
        ],
        colors: {
            // These map almost 1:1 with VS Code UI colors
            'editor.background': '#2b2b2b',
            'editor.foreground': '#a9b7c6',
            'editor.lineHighlightBackground': '#323232',
            'editorLineNumber.foreground': '#606366',
            'editorIndentGuide.background': '#373737',
        }
    });
};