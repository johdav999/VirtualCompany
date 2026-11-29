using VirtualCompany.Shared.Charts;

namespace VirtualCompany.Application.Reporting;

public interface IChartImageRenderer
{
    Task<ChartImage> RenderAsync(ChartDefinition chart, int width, int height, CancellationToken cancellationToken);
}

public sealed record ChartImage(byte[] Png, int Width, int Height, string RendererVersion);
