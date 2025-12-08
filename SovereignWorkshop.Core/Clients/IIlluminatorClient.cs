using SovereignWorkshop.Core.Models.Illuminator;

namespace SovereignWorkshop.Core.Clients;

public interface IIlluminatorClient
{
    Task<FileReference> UploadFileAndDescribeAsync(Stream fileStream, string fileName);
}
