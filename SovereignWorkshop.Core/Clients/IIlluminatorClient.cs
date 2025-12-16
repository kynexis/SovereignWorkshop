namespace SovereignWorkshop.Core.Clients;

/// <summary>
/// Client for interacting with the SovereignWorkshop.Illuminator service.
/// </summary>
public interface IIlluminatorClient
{
    /// <summary>
    /// Requests the Illuminator service to download and describe an image from the given URL.
    /// </summary>
    /// <param name="fileUrl">The publicly accessible URL of the file to describe.</param>
    /// <returns>The textual description of the image, or null if the operation fails.</returns>
    Task<string?> DescribeUrlAsync(string fileUrl);

    /// <summary>
    /// Uploads a file (stream) to the Illuminator service and returns the public file URL on success.
    /// </summary>
    Task<string?> UploadAttachmentAsync(string localFilePath, CancellationToken ct = default);
    
    /// <summary>
    /// When the Illuminator runs on the same host, return a validated local file URI that can be passed
    /// to DescribeUrlAsync. This keeps UploadAttachmentAsync available for remote-hosted scenarios.
    /// Returns a file:// absolute URI on success, null on failure.
    /// </summary>
    Task<string?> GetLocalFileUriAsync(string localFilePath, CancellationToken ct = default);
}