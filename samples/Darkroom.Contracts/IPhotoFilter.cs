using System.Threading;
using System.Threading.Tasks;
using NetWasm.UI.Workers;

namespace Darkroom.Contracts;

/// <summary>Edits photos in Web Workers. A photo is cut into strips, and each worker of the pool edits one at a time.</summary>
[WorkerContract(Worker = "Darkroom.Filters")]
public interface IPhotoFilter
{
    /// <summary>
    /// Edits a strip of a photo that is <paramref name="width"/> by <paramref name="height"/> pixels.
    /// <paramref name="rgba"/> holds whole rows, four bytes a pixel, the first of them row <paramref name="firstRow"/>.
    /// <paramref name="tones"/> has the new value for each of the 256 tones. Warmth and saturation go from -100 to 100,
    /// vignette and grain from 0 to 100.
    /// </summary>
    Task<byte[]> ApplyAsync(
        byte[] rgba, byte[] tones, int warmth, int saturation, int vignette, int grain, int width, int height, int firstRow,
        CancellationToken cancellationToken = default);
}
