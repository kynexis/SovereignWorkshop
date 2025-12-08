namespace SovereignWorkshop.Illuminator.Services;

public interface IIlluminatorService
{
    Task<string> DescribeImageAsync(string filePath);
}
