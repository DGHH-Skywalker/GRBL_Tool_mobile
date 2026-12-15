using LaserMobile.Application;
using LaserMobile.Domain;
using LaserMobile.Imaging.Skia;

namespace LaserMobile.AndroidApp;

public sealed partial class MainActivity
{
    // Retain only in-memory models during a configuration change. UI objects, USB handles,
    // confirmations and command intents must never cross the Activity boundary.
    private sealed class RetainedDraft : Java.Lang.Object
    {
        public ValidatedImport? Source;
        public StoredJob? Job;
        public ProgramAnalysis? Analysis;
        public ImagePreparation? Image;
        public RunningArtwork? Active;
        public ExecutionBinding? Result;
        public bool Current;
    }

#pragma warning disable CS0672, CA1422
    public override Java.Lang.Object? OnRetainNonConfigurationInstance() => new RetainedDraft
    {
        Source = source, Job = selected, Analysis = prepared, Image = imagePreparation,
        Active = runningArtwork, Current = draft.IsCurrent,
        Result = lastRun?.Matches(CurrentSession()?.Snapshot, selected, draft.Revision) == true ? lastRun : null
    };

    private bool RestoreConfigurationDraft()
    {
        if (LastNonConfigurationInstance is not RetainedDraft previous) return false;
        source = previous.Source;
        selected = previous.Job;
        prepared = previous.Analysis;
        imagePreparation = previous.Image;
        runningArtwork = previous.Active;
        if (source is null) return true;
        jobName = selected?.Name ?? source.Name;
        if (prepared is not null)
        {
            preview = new ToolpathPreview(prepared);
            if (previous.Current && selected is not null)
            {
                draft.Commit(draft.Revision);
                if (previous.Result is { } binding) lastRun = binding with { Revision = draft.Revision };
            }
            artwork.Text = previous.Current ? Description() : $"{jobName}\n输入已变化，请重新生成任务";
        }
        else
        {
            artwork.Text = $"{source.Name}\n已检查 · {source.Bytes.Length / 1000.0:0.#} KB";
            if (source.Kind == ImportKind.Bitmap) _ = RecoverThumbnail(source);
        }
        FitPreviews();
        return true;
    }
#pragma warning restore CS0672, CA1422

    private async Task RecoverThumbnail(ValidatedImport input)
    {
        try
        {
            var bitmap = await Task.Run(() => DecodeSourceThumbnail(input.Bytes));
            if (IsDestroyed || !ReferenceEquals(input, source) || prepared is not null) { bitmap.Dispose(); return; }
            sourceThumbnail = bitmap;
            FitPreviews();
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidDataException)
        {
            if (!IsDestroyed && ReferenceEquals(input, source)) ShowError("图片预览恢复失败，请重新导入");
        }
    }
}
