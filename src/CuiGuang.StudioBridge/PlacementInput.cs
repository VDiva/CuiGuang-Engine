using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    sealed partial class Viewport
    {
        readonly record struct PlacementSample(string Path, float X, float Y, float Step, string? Shape,
            Modeling.ModelPart? Part = null);
        PlacementSample? placementPointer;
        AssetPlacement? placement;
        string? invalidPreview;

        void CancelPlacement()
        {
            CancelRead();
            if (placementPointer != null || placement != null) handlesDirty = dirty = true;
            placementPointer = null;
            placement = null;
            invalidPreview = null;
        }

        bool Matches(PlacementSample sample) => placement != null && placement.Shape == sample.Shape &&
            placement.Part == sample.Part && (sample.Shape != null ||
            string.Equals(placement.Asset?.Path,sample.Path,StringComparison.OrdinalIgnoreCase));

        AssetPlacement ResolvePlacement(PlacementSample sample)
        {
            if (placement == null || placement.Shape != sample.Shape || placement.Part != sample.Part ||
                sample.Shape == null && !string.Equals(placement.Asset?.Path, sample.Path, StringComparison.OrdinalIgnoreCase))
                placement = sample.Shape != null
                    ? new AssetPlacement(doc.Scene, null, VisibleScene, sample.Shape)
                    : doc.PreviewPlacement(sample.Path, VisibleScene, sample.Part);
            placement.Move(camera, sample.X, sample.Y, (float)width / height, sample.Step, before2D != null);
            return placement;
        }

        void UpdatePlacement()
        {
            // The input pipe can receive dozens of samples per frame. Decode
            // only on entry and run one pick for the latest pointer position.
            if (placementPointer is not { } pointer || invalidPreview == pointer.Path) return;
            if (!dirty && !flight.Moving) return;
            try
            {
                if (!Matches(pointer) && pointer.Shape == null && QueueRead(pointer.Path,pointer.Part))
                {
                    placement = null;
                    return;
                }
                ResolvePlacement(pointer);
            }
            catch (Exception e)
            {
                placement = null;
                invalidPreview = pointer.Path;
                Reply(new { kind = "log", message = "无法预览拖入的资源 · " + e.GetBaseException().Message });
            }
        }

        void Place(PlacementSample pointer)
        {
            try
            {
                // Mouse-up can precede the next draw, or even the first hover.
                // Re-pick at release rather than committing the last shown hit.
                doc.Place(ResolvePlacement(pointer), camera);
                Bind(doc.Scene);
            }
            catch
            {
                if (scene != doc.Scene) Bind(doc.Scene);
                throw;
            }
            finally { CancelPlacement(); }
        }
    }
}
