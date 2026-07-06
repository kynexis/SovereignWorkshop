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
}
