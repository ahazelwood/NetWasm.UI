using System.Threading;
using System.Threading.Tasks;
using Darkroom.Contracts;
using NetWasm.UI.Workers;

namespace Darkroom.Filters;

/// <summary>Runs <see cref="PhotoFilter"/> in a Web Worker.</summary>
[WorkerService]
public sealed class PhotoFilterService : IPhotoFilter
{
    public async Task<byte[]> ApplyAsync(
        byte[] rgba, byte[] tones, int warmth, int saturation, int vignette, int grain, int width, int height, int firstRow,
        CancellationToken cancellationToken)
    {
        var filter = new PhotoFilter(tones, warmth, saturation, vignette, grain, width, height);
        var rows = rgba.Length / (4 * width);
        for (var row = 0; row < rows; row++)
        {
            filter.Apply(rgba, row * 4 * width, firstRow + row);
            if (row % 32 == 31)
            {
                // Lets a cancel from the page through: the user stopped a save.
                await Worker.YieldAsync(cancellationToken);
            }
        }

        return rgba;
    }
}
