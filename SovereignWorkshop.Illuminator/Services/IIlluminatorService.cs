namespace SovereignWorkshop.Illuminator.Services;

public interface IIlluminatorService
{
    Task<string> DescribeImageFromUrlAsync(string fileUrl);
}
