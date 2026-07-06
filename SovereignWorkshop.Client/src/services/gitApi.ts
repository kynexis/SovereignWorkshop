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

export interface GitBranchEntry {
    name: string;
    isCurrent: boolean;
    upstream: string | null;
    lastCommitShortSha: string;
    lastCommitMessage: string;
    lastCommitDate: string;
}

export interface GitBranchesResponse {
    branches: GitBranchEntry[];
    currentBranch: string;
}

export async function getGitBranches(): Promise<GitBranchesResponse> {
    const res = await fetch(`${apiBase}/git/branches`);
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Git branches failed: ${err}`);
    }
    return res.json() as Promise<GitBranchesResponse>;
}

export async function createBranch(name: string, startPoint?: string): Promise<{ message: string }> {
    const res = await fetch(`${apiBase}/git/branches`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name, startPoint: startPoint || null }),
    });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Create branch failed: ${err}`);
    }
    return res.json() as Promise<{ message: string }>;
}

export async function checkoutBranch(branchName: string): Promise<{ message: string }> {
    const res = await fetch(`${apiBase}/git/checkout`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ branchName }),
    });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Checkout branch failed: ${err}`);
    }
    return res.json() as Promise<{ message: string }>;
}

export async function deleteBranch(name: string, force = false): Promise<{ message: string }> {
    const res = await fetch(`${apiBase}/git/branches/${encodeURIComponent(name)}?force=${force}`, {
        method: 'DELETE',
    });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Delete branch failed: ${err}`);
    }
    return res.json() as Promise<{ message: string }>;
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
