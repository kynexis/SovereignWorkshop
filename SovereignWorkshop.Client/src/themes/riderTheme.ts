import * as monaco from '@codingame/monaco-vscode-editor-api';

export const defineRiderTheme = () => {
    monaco.editor.defineTheme('islands-dark', {
        base: 'vs-dark',
        inherit: true,
        rules: [
            // --- SYNTAX OVERRIDES ---
            { token: 'comment', foreground: '#67BB5D', fontStyle: 'italic' },
            { token: 'keyword', foreground: '56a8f5' },
            { token: 'string', foreground: '6aab73' },
            { token: 'number', foreground: '2aacb8' },

            { token: 'type', foreground: '#AE86EE' },
            { token: 'class', foreground: '#AE86EE' },
            { token: 'interface', foreground: '#AE86EE' },
            { token: 'struct', foreground: '#AE86EE' },
            { token: 'enum', foreground: '#AE86EE' },
            { token: 'enumMember', foreground: '#AE86EE' },
            { token: 'namespace', foreground: '#AE86EE' },

            { token: 'operator', foreground: 'bcbec4' },
            { token: 'punctuation', foreground: 'bcbec4' },

            // --- TSX / JSX SPECIFIC RULES (Fixes the white tags/attributes) ---
            { token: 'tag', foreground: '56a8f5' },
            { token: 'attribute.name', foreground: '57b6bf' },
            { token: 'attribute.value', foreground: '6aab73' },
            { token: 'delimiter.html', foreground: 'bcbec4' },

            // --- PRIVATE/INTERNAL FIELDS (Teal/Light Blue) ---
            { token: 'field', foreground: '57b6bf' },
            { token: 'property', foreground: '57b6bf' },
            { token: 'variable.other.member', foreground: '57b6bf' },
            { token: 'variable.other.property', foreground: '57b6bf' },

            // --- LOCAL VARIABLES & PARAMETERS (White/Gray) ---
            { token: 'variable', foreground: 'bcbec4' },
            { token: 'parameter', foreground: 'bcbec4' },

            // --- METHODS & FUNCTIONS ---
            { token: 'function', foreground: '#36AB81' },
            { token: 'method', foreground: '#36AB81' },
            { token: 'macro', foreground: '56a8f5', fontStyle: 'bold' },
            { token: 'decorator', foreground: 'bbb529' },
            { token: 'regexp', foreground: '2aacb8' }
        ],
        colors: {
            'editor.background': '#191A1C',
            'editor.foreground': '#bcbec4',
            'editor.lineHighlightBackground': '#2b2d30',
            'editorLineNumber.foreground': '#4e5157',
            'editorLineNumber.activeForeground': '#a1a3ab',
            'editor.selectionBackground': '#25324d',
            'editorCursor.foreground': '#bcbec4',

            'editorIndentGuide.background1': '#2b2d30',
            'editorIndentGuide.activeBackground1': '#4e5157',
            'editorWhitespace.foreground': '#3c3f41',
            'editorWarning.foreground': '#e8a33e',
        }
    });
};