const apiBase = import.meta.env.VITE_API_BASE_URL || '/api';

export interface GitFileStatus {
    path: string;
    status: string;
}

export interface GitStatusResponse {
    files: GitFileStatus[];
}

export interface GitCommitEntry {
    sha: string;
    shortSha: string;
    message: string;
    authorName: string;
    authorEmail: string;
    when: string;
}

export interface GitLogResponse {
    commits: GitCommitEntry[];
}

export interface GitCommitResponse {
    sha: string;
    shortSha: string;
}

export interface GitDiffResponse {
    path: string;
    status: string;
    original: string | null;
    modified: string | null;
}

export async function getGitStatus(): Promise<GitStatusResponse> {
    const res = await fetch(`${apiBase}/git/status`);
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Git status failed: ${err}`);
    }
    return res.json() as Promise<GitStatusResponse>;
}

export async function gitCommit(message: string, paths: string[]): Promise<GitCommitResponse> {
    const res = await fetch(`${apiBase}/git/commit`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ message, paths }),
    });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Git commit failed: ${err}`);
    }
    return res.json() as Promise<GitCommitResponse>;
}

export async function getGitLog(count = 50): Promise<GitLogResponse> {
    const res = await fetch(`${apiBase}/git/log?count=${count}`);
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Git log failed: ${err}`);
    }
    return res.json() as Promise<GitLogResponse>;
}

export async function getGitDiff(path: string): Promise<GitDiffResponse> {
    const encodedPath = path.split('/').map(encodeURIComponent).join('/');
    const res = await fetch(`${apiBase}/git/diff/${encodedPath}`);
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Git diff failed: ${err}`);
    }
    return res.json() as Promise<GitDiffResponse>;
}
