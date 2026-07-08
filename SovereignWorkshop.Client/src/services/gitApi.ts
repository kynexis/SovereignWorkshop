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
    aheadBy: number;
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

export interface GitMergeResponse {
    success: boolean;
    hasConflicts: boolean;
    message: string;
}

export interface GitRebaseResponse {
    success: boolean;
    hasConflicts: boolean;
    message: string;
}

export interface GitConflictEntry {
    path: string;
    ours: string | null;
    theirs: string | null;
    base: string | null;
}

export interface GitConflictResponse {
    conflicts: GitConflictEntry[];
}

export interface GitRepoState {
    isMerging: boolean;
    isRebasing: boolean;
    hasConflicts: boolean;
    currentBranch: string;
}

export async function gitMerge(sourceBranch: string): Promise<GitMergeResponse> {
    const res = await fetch(`${apiBase}/git/merge`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ sourceBranch }),
    });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Merge failed: ${err}`);
    }
    return res.json() as Promise<GitMergeResponse>;
}

export async function gitMergeAbort(): Promise<{ message: string }> {
    const res = await fetch(`${apiBase}/git/merge/abort`, { method: 'POST' });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Merge abort failed: ${err}`);
    }
    return res.json() as Promise<{ message: string }>;
}

export async function gitRebase(ontoBranch: string): Promise<GitRebaseResponse> {
    const res = await fetch(`${apiBase}/git/rebase`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ ontoBranch }),
    });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Rebase failed: ${err}`);
    }
    return res.json() as Promise<GitRebaseResponse>;
}

export async function gitRebaseContinue(): Promise<GitRebaseResponse> {
    const res = await fetch(`${apiBase}/git/rebase/continue`, { method: 'POST' });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Rebase continue failed: ${err}`);
    }
    return res.json() as Promise<GitRebaseResponse>;
}

export async function gitRebaseAbort(): Promise<{ message: string }> {
    const res = await fetch(`${apiBase}/git/rebase/abort`, { method: 'POST' });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Rebase abort failed: ${err}`);
    }
    return res.json() as Promise<{ message: string }>;
}

export async function getGitConflicts(): Promise<GitConflictResponse> {
    const res = await fetch(`${apiBase}/git/conflicts`);
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Get conflicts failed: ${err}`);
    }
    return res.json() as Promise<GitConflictResponse>;
}

export async function resolveConflict(path: string, resolution: 'ours' | 'theirs'): Promise<{ message: string }> {
    const res = await fetch(`${apiBase}/git/conflicts/resolve`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ path, resolution }),
    });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Resolve conflict failed: ${err}`);
    }
    return res.json() as Promise<{ message: string }>;
}

export async function getGitRepoState(): Promise<GitRepoState> {
    const res = await fetch(`${apiBase}/git/state`);
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Get repo state failed: ${err}`);
    }
    return res.json() as Promise<GitRepoState>;
}

export interface GenerateCommitMessageResponse {
    message: string;
}

export async function generateCommitMessage(paths: string[]): Promise<GenerateCommitMessageResponse> {
    const res = await fetch(`${apiBase}/git/commit-message/generate`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ paths }),
    });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Generate commit message failed: ${err}`);
    }
    return res.json() as Promise<GenerateCommitMessageResponse>;
}

export interface GitRemoteInfo {
    name: string;
    url: string;
}

export interface GitRemotesResponse {
    remotes: GitRemoteInfo[];
}

export interface GitPushResponse {
    success: boolean;
    message: string;
    error: string | null;
}

export interface GitPullResponse {
    success: boolean;
    message: string;
    error: string | null;
    updatesReceived: number;
}

export async function getGitRemotes(): Promise<GitRemotesResponse> {
    const res = await fetch(`${apiBase}/git/remotes`);
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Get remotes failed: ${err}`);
    }
    return res.json() as Promise<GitRemotesResponse>;
}

export async function gitPush(): Promise<GitPushResponse> {
    const res = await fetch(`${apiBase}/git/push`, { method: 'POST' });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Git push failed: ${err}`);
    }
    return res.json() as Promise<GitPushResponse>;
}

export async function gitPull(): Promise<GitPullResponse> {
    const res = await fetch(`${apiBase}/git/pull`, { method: 'POST' });
    if (!res.ok) {
        const err = await res.text();
        throw new Error(`Git pull failed: ${err}`);
    }
    return res.json() as Promise<GitPullResponse>;
}
