using Microsoft.AspNetCore.Mvc;
using SovereignWorkshop.Server.Models.Git;
using SovereignWorkshop.Server.Services;

namespace SovereignWorkshop.Server.Controllers;

[ApiController]
[Route("api/git")]
public class GitController : ControllerBase
{
    private readonly GitService _gitService;
    private readonly ILogger<GitController> _logger;

    public GitController(GitService gitService, ILogger<GitController> logger)
    {
        _gitService = gitService;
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
    }
