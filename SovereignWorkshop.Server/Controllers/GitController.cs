using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Server.Models.Git;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/git")]
public class GitController : ControllerBase
{
    private readonly GitService _gitService;
    private readonly GenerateCommitMessageService _commitMessageService;
    private readonly ILogger<GitController> _logger;

    public GitController(GitService gitService, GenerateCommitMessageService commitMessageService, ILogger<GitController> logger)
    {
        _gitService = gitService;
        _commitMessageService = commitMessageService;
        _logger = logger;
    }

    [HttpGet("status")]
    public IActionResult GetStatus()
    {
        try
        {
            var files = _gitService.GetStatus();
            return Ok(new GitStatusResponse(files));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting git status");
            return StatusCode(500, new { error = "Failed to get git status" });
        }
    }

    [HttpPost("commit")]
    public IActionResult Commit([FromBody] GitCommitRequest request)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(request.Message))
            {
                return BadRequest(new { error = "Commit message is required" });
            }

            if (request.Paths == null || request.Paths.Count == 0)
            {
                return BadRequest(new { error = "No files selected" });
            }

            var response = _gitService.Commit(request.Paths, request.Message);
            return Ok(response);
        }
        catch (LibGit2Sharp.EmptyCommitException)
        {
            return BadRequest(new { error = "No changes to commit" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error committing: {Message}", request?.Message);
            return StatusCode(500, new { error = "Failed to commit" });
        }
    }

    [HttpGet("log")]
    public IActionResult GetLog([FromQuery] int count = 50)
    {
        try
        {
            count = Math.Clamp(count, 1, 500);
            var commits = _gitService.GetLog(count);
            return Ok(new GitLogResponse(commits));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting git log");
            return StatusCode(500, new { error = "Failed to get git log" });
        }
    }

        [HttpGet("diff/{**path}")]
        public IActionResult GetDiff(string path)
        {
            try
            {
                var diff = _gitService.GetDiff(path);
                if (diff == null)
                    return NotFound(new { error = "File not found in git status" });
                return Ok(diff);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting diff for {Path}", path);
                return StatusCode(500, new { error = "Failed to get diff" });
            }
        }

        [HttpGet("branches")]
        public IActionResult GetBranches()
        {
            try
            {
                var branches = _gitService.GetBranches();
                var current = branches.FirstOrDefault(b => b.IsCurrent)?.Name ?? "";
                return Ok(new GitBranchesResponse(branches, current));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting git branches");
                return StatusCode(500, new { error = "Failed to get git branches" });
            }
        }

        [HttpPost("branches")]
        public IActionResult CreateBranch([FromBody] GitCreateBranchRequest request)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.Name))
                {
                    return BadRequest(new { error = "Branch name is required" });
                }

                _gitService.CreateBranch(request.Name, request.StartPoint);
                return Ok(new { message = $"Branch '{request.Name}' created" });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error creating branch");
                return StatusCode(500, new { error = "Failed to create branch" });
            }
        }

        [HttpPost("checkout")]
        public IActionResult CheckoutBranch([FromBody] GitCheckoutRequest request)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.BranchName))
                {
                    return BadRequest(new { error = "Branch name is required" });
                }

                _gitService.CheckoutBranch(request.BranchName);
                return Ok(new { message = $"Checked out '{request.BranchName}'" });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error checking out branch");
                return StatusCode(500, new { error = "Failed to checkout branch" });
            }
        }

        [HttpDelete("branches/{name}")]
        public IActionResult DeleteBranch(string name, [FromQuery] bool force = false)
        {
            try
            {
                _gitService.DeleteBranch(name, force);
                return Ok(new { message = $"Branch '{name}' deleted" });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error deleting branch");
                return StatusCode(500, new { error = "Failed to delete branch" });
            }
        }

        [HttpPost("merge")]
        public IActionResult Merge([FromBody] GitMergeRequest request)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.SourceBranch))
                {
                    return BadRequest(new { error = "Source branch is required" });
                }

                var response = _gitService.Merge(request.SourceBranch);
                if (response.HasConflicts)
                {
                    return Ok(new { success = false, hasConflicts = true, message = response.Message });
                }
                return Ok(new { success = true, hasConflicts = false, message = response.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error merging branch");
                return StatusCode(500, new { error = "Failed to merge" });
            }
        }

        [HttpPost("merge/abort")]
        public IActionResult MergeAbort()
        {
            try
            {
                _gitService.MergeAbort();
                return Ok(new { message = "Merge aborted" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error aborting merge");
                return StatusCode(500, new { error = "Failed to abort merge" });
            }
        }

        [HttpPost("rebase")]
        public IActionResult Rebase([FromBody] GitRebaseRequest request)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(request.OntoBranch))
                {
                    return BadRequest(new { error = "Target branch is required" });
                }

                var response = _gitService.RebaseStart(request.OntoBranch);
                if (response.HasConflicts)
                {
                    return Ok(new { success = false, hasConflicts = true, message = response.Message });
                }
                return Ok(new { success = true, hasConflicts = false, message = response.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error rebasing");
                return StatusCode(500, new { error = "Failed to rebase" });
            }
        }

        [HttpPost("rebase/continue")]
        public IActionResult RebaseContinue()
        {
            try
            {
                var response = _gitService.RebaseContinue();
                if (response.HasConflicts)
                {
                    return Ok(new { success = false, hasConflicts = true, message = response.Message });
                }
                return Ok(new { success = true, hasConflicts = false, message = response.Message });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error continuing rebase");
                return StatusCode(500, new { error = "Failed to continue rebase" });
            }
        }

        [HttpPost("rebase/abort")]
        public IActionResult RebaseAbort()
        {
            try
            {
                _gitService.RebaseAbort();
                return Ok(new { message = "Rebase aborted" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error aborting rebase");
                return StatusCode(500, new { error = "Failed to abort rebase" });
            }
        }

        [HttpGet("conflicts")]
        public IActionResult GetConflicts()
        {
            try
            {
                var conflicts = _gitService.GetConflicts();
                return Ok(new GitConflictResponse(conflicts));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting conflicts");
                return StatusCode(500, new { error = "Failed to get conflicts" });
            }
        }

        [HttpPost("conflicts/resolve")]
        public IActionResult ResolveConflict([FromBody] GitConflictResolveRequest request)
        {
            try
            {
                _gitService.ResolveConflict(request.Path, request.Resolution);
                return Ok(new { message = $"Conflict resolved for '{request.Path}'" });
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error resolving conflict for {Path}", request.Path);
                return StatusCode(500, new { error = "Failed to resolve conflict" });
            }
        }

        [HttpPost("commit-message/generate")]
        public async Task<IActionResult> GenerateCommitMessage([FromBody] GenerateCommitMessageRequest request)
        {
            try
            {
                if (request.Paths == null || request.Paths.Count == 0)
                {
                    return BadRequest(new { error = "No files selected" });
                }

                var message = await _commitMessageService.GenerateAsync(request.Paths);
                return Ok(new GenerateCommitMessageResponse(message));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating commit message");
                return StatusCode(500, new { error = "Failed to generate commit message" });
            }
        }

        [HttpGet("state")]
        public IActionResult GetRepoState()
        {
            try
            {
                var state = _gitService.GetRepoState();
                return Ok(state);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting repo state");
                return StatusCode(500, new { error = "Failed to get repo state" });
            }
        }

        [HttpGet("remotes")]
        public IActionResult GetRemotes()
        {
            try
            {
                var remotes = _gitService.GetRemotes();
                return Ok(new GitRemotesResponse(remotes));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting git remotes");
                return StatusCode(500, new { error = "Failed to get git remotes" });
            }
        }

        [HttpPost("push")]
        public IActionResult Push()
        {
            try
            {
                var response = _gitService.Push();
                if (!response.Success)
                {
                    return BadRequest(new { success = false, message = response.Message, error = response.Error });
                }
                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error pushing");
                return StatusCode(500, new { error = "Failed to push" });
            }
        }

        [HttpPost("pull")]
        public IActionResult Pull()
        {
            try
            {
                var response = _gitService.Pull();
                if (!response.Success && response.Error != null)
                {
                    return Ok(new { success = false, message = response.Message, error = response.Error, updatesReceived = response.UpdatesReceived });
                }
                return Ok(response);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error pulling");
                return StatusCode(500, new { error = "Failed to pull" });
            }
        }
    }
