using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using LabelForge.App.Rendering;
using LabelForge.Core.Editing;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.App.ViewModels;

public partial class DesignerViewModel
{
    // Two static layers can each retain 64 MB, in addition to the ordinary underlay.
    private const long MaxGesturePixels = 16_000_000;
    private GestureSession? _gestureSession;
    private int _previewEpoch;
    private readonly SemaphoreSlim _gesturePreparation = new(1, 1);
    private readonly RenderQueue<MovingLayerRequest, MovingLayerResult> _movingLayerQueue =
        new(RenderMovingLayer);

    [ObservableProperty]
    public partial CanvasGesturePreview? GesturePreview { get; set; }

    [ObservableProperty]
    public partial Vector GestureOffset { get; set; }

    private sealed class GestureSession(
        LabelDocument document, RenderRequest input, GestureKind kind,
        IReadOnlyList<Element> live, GestureLayerPlan plan, DotRect viewport,
        string snapshot)
    {
        public LabelDocument Document { get; } = document;
        public RenderRequest Input { get; } = input;
        public GestureKind Kind { get; } = kind;
        public IReadOnlyList<Element> Live { get; } = live;
        public GestureLayerPlan Plan { get; } = plan;
        public DotRect Viewport { get; } = viewport;
        public string LatestState { get; set; } = snapshot;
        public string RequestedState { get; set; } = snapshot;
        public bool Ready { get; set; }
        public CancellationTokenSource Cancellation { get; } = new();
    }

    private sealed record MovingLayerRequest(
        RenderRequest Input, IReadOnlyList<Element> Elements, DotRect Bounds);

    private sealed record MovingLayerResult(Bitmap? Bitmap, DotRect Bounds);

    public void BeginGesturePreview(GestureKind kind, IReadOnlyList<Element> elements, string snapshot)
    {
        SetCanvasGestureActive(true);
        StopGesturePreview();
        if (Document.Dpmm != 24 || Underlay is null) return;

        GestureLayerPlan livePlan = GestureLayers.Split(Document, elements);
        if (!livePlan.CanComposite) return;

        // The frozen layer covers the old fixed margin and reaches further only for an
        // element parked further out, so the larger pasteboard does not push ordinary
        // gestures past the pixel budget.
        var input = CaptureRenderRequest();
        var footprints = ElementBoundsCalculator.ForDocument(input.Document, input.CsvPreviewValues, input.Now);
        int margin = Math.Max(
            Units.MmToDots(ElementPlacement.MinimumPasteboardMarginMm, Document.Dpmm),
            ElementPlacement.PreviewMarginDots(
                Document, Document.Elements.Where(e => e.IsVisible).Select(footprints.GetBounds)));
        var viewport = new DotRect(-margin, -margin,
            Document.WidthDots + 2 * margin, Document.HeightDots + 2 * margin);
        if (!CanRenderLayer(viewport) || livePlan.Moving.Any(e => e.X < -margin || e.Y < -margin)) return;

        var frozen = input.Document;
        ElementSnapshot.Restore(snapshot, frozen.Elements);
        var ids = livePlan.Moving.Select(e => e.Id).ToHashSet();
        GestureLayerPlan plan = GestureLayers.Split(frozen, frozen.Elements.Where(e => ids.Contains(e.Id)).ToList());
        var session = new GestureSession(Document, input, kind, livePlan.Moving, plan,
            viewport, snapshot);

        _previewEpoch++;
        _renderCts?.Cancel();
        _gestureSession = session;
        GestureOffset = default;
        PrepareGesturePreview(session);
    }

    private async void PrepareGesturePreview(GestureSession session)
    {
        Task<Bitmap?>[] tasks = [];
        bool transferred = false;
        bool preparing = false;
        try
        {
            CancellationToken token = session.Cancellation.Token;
            await _gesturePreparation.WaitAsync(token);
            preparing = true;
            MovingLayerRequest moving = CreateMovingRequest(session, session.RequestedState);
            tasks =
            [
                Task.Run(() => RenderGestureLayer(session.Input, session.Plan.Below,
                    session.Viewport, RenderOutput.Pixels), token),
                Task.Run(() => RenderGestureLayer(moving.Input, moving.Elements,
                    moving.Bounds, RenderOutput.TransparentPixels), token),
                Task.Run(() => RenderGestureLayer(session.Input, session.Plan.Above,
                    session.Viewport, RenderOutput.TransparentPixels), token),
            ];
            await Task.WhenAll(tasks);
            // A resize may have overtaken preparation. Keep the fixed layers and
            // refresh just the moving one before publishing the first composite.
            while (!token.IsCancellationRequested && session.LatestState != session.RequestedState)
            {
                session.RequestedState = session.LatestState;
                moving = CreateMovingRequest(session, session.RequestedState);
                tasks[1].Result?.Dispose();
                tasks[1] = Task.Run(() => RenderGestureLayer(moving.Input, moving.Elements,
                    moving.Bounds, RenderOutput.TransparentPixels), token);
                await tasks[1];
            }
            if (!ReferenceEquals(_gestureSession, session) || !ReferenceEquals(Document, session.Document)) return;

            GesturePreview = new CanvasGesturePreview(tasks[0].Result, tasks[1].Result, tasks[2].Result,
                session.Viewport, moving.Bounds);
            transferred = true;
            session.Ready = true;
            CanvasRevision++;
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // The ordinary render owns diagnostics and remains available if a layer fails.
            if (ReferenceEquals(_gestureSession, session))
            {
                StopGesturePreview();
                ScheduleRender(delayMs: 0, live: true);
            }
        }
        finally
        {
            if (!transferred)
                foreach (var task in tasks)
                    if (task.IsCompletedSuccessfully) task.Result?.Dispose();
            if (preparing) _gesturePreparation.Release();
        }
    }

    private bool UpdateGesturePreview()
    {
        if (_gestureSession is not { } session) return false;
        if (!ReferenceEquals(Document, session.Document) ||
            Document.WidthDots != session.Input.Document.WidthDots || Document.HeightDots != session.Input.Document.HeightDots ||
            session.Live.Any(e => !Document.Elements.Contains(e) ||
                e.X < session.Viewport.X || e.Y < session.Viewport.Y))
        {
            StopGesturePreview();
            return false;
        }

        var bounds = new ElementBoundsCalculator(dpmm: Document.Dpmm);
        PlacementWarning = DescribePlacement(Document.Elements.Where(e => e.IsVisible)
            .Select(e => (Element: e, Status: ElementPlacement.Classify(e, bounds.GetBounds(e), Document)))
            .Where(e => e.Status != PlacementStatus.Inside).ToList());
        CanvasRevision++;

        if (session.Kind != GestureKind.Move)
        {
            string state = ElementSnapshot.Capture(session.Live);
            session.LatestState = state;
            if (session.Ready && state != session.RequestedState) QueueMovingLayer(session, state);
        }
        return true;
    }

    private async void QueueMovingLayer(GestureSession session, string state)
    {
        session.RequestedState = state;
        MovingLayerResult? result = null;
        try
        {
            MovingLayerRequest request = CreateMovingRequest(session, state);
            result = await _movingLayerQueue.RequestAsync(request, session.Cancellation.Token);
            if (result is null) return;
            if (!ReferenceEquals(_gestureSession, session) || state != session.LatestState || GesturePreview is not { } preview) return;
            preview.ReplaceMoving(result.Bitmap, result.Bounds);
            result = null;
            CanvasRevision++;
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (ReferenceEquals(_gestureSession, session) && state == session.LatestState)
            {
                StopGesturePreview();
                ScheduleRender(delayMs: 0, live: true);
            }
        }
        finally
        {
            result?.Bitmap?.Dispose();
        }
    }

    private static MovingLayerRequest CreateMovingRequest(GestureSession session, string state)
    {
        List<Element> elements = LabelDocumentJson.DeserializeElements(state);
        List<Element> measured = LabelDocumentJson.DeserializeElements(state);
        RenderRequest input = session.Input;
        var substitutor = new TemplateSubstitutor(input.Document.Markers);
        string Resolve(string text) => substitutor.Substitute(text,
            inner => VariableValues.ForPreview(input.Document, inner, input.Now, input.CsvPreviewValues));
        foreach (Element element in measured)
        {
            switch (element)
            {
                case TextElement text: text.Text = Resolve(text.Text); break;
                case BarcodeElement barcode: barcode.Data = Resolve(barcode.Data); break;
                case QrCodeElement qr: qr.Data = Resolve(qr.Data); break;
                case DataMatrixElement matrix: matrix.Data = Resolve(matrix.Data); break;
                case Pdf417Element pdf: pdf.Data = Resolve(pdf.Data); break;
            }
        }
        DotRect viewport = GestureLayers.GetMovingViewport(measured);
        if (!CanRenderLayer(viewport)) throw new InvalidOperationException("Gesture layer exceeds the pixel budget.");
        return new MovingLayerRequest(input, elements, viewport);
    }

    private static MovingLayerResult RenderMovingLayer(MovingLayerRequest request, CancellationToken token) =>
        new(RenderGestureLayer(request.Input, request.Elements, request.Bounds,
            RenderOutput.TransparentPixels), request.Bounds);

    private static Bitmap? RenderGestureLayer(RenderRequest input, IReadOnlyList<Element> elements,
        DotRect viewport, RenderOutput output)
    {
        LabelDocument document = input.Document;
        if (elements.Count == 0) return null;
        string zpl = new ZplGenerator().GeneratePreviewLayer(document, elements, viewport);
        zpl = new TemplateSubstitutor(document.Markers).Substitute(zpl,
            inner => VariableValues.ForPreview(document, inner, input.Now, input.CsvPreviewValues));
        RenderResult result = new BinaryKitsRenderer().Render(zpl,
            Units.DotsToMm(viewport.Width, document.Dpmm), Units.DotsToMm(viewport.Height, document.Dpmm),
            document.Dpmm, output: output);
        if (!result.HasImage || result.Errors.Count > 0)
            throw new InvalidOperationException("Could not render the gesture layer.");
        return RenderBitmap.From(result);
    }

    private static bool CanRenderLayer(DotRect viewport) =>
        viewport.Width > 0 && viewport.Height > 0 && (long)viewport.Width * viewport.Height <= MaxGesturePixels;

    public void EndGesturePreview(bool committed)
    {
        SetCanvasGestureActive(false);
        if (_gestureSession is not { } session) return;
        _gestureSession = null;
        _previewEpoch++;
        session.Cancellation.Cancel();
        session.Cancellation.Dispose();
        if (committed) return;
        ClearGestureImages();
        ScheduleRender(delayMs: 0, live: true);
    }

    private void ClearGestureImages()
    {
        CanvasGesturePreview? previous = GesturePreview;
        GesturePreview = null;
        GestureOffset = default;
        previous?.Dispose();
    }

    private void StopGesturePreview()
    {
        bool hadPreview = _gestureSession is not null || GesturePreview is not null;
        if (_gestureSession is { } session)
        {
            _gestureSession = null;
            session.Cancellation.Cancel();
            session.Cancellation.Dispose();
        }
        if (hadPreview) _previewEpoch++;
        ClearGestureImages();
    }

    partial void OnDocumentChanged(LabelDocument value)
    {
        // Undo can restore the same IDs and names on new element instances.
        _outlineSignature = null;
        _previewEpoch++;
        StopGesturePreview();
        _renderCts?.Cancel();
    }
}
