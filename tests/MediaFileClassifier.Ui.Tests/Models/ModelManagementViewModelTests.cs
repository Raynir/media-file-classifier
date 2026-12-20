using System.Globalization;
using MediaFileClassifier.Infrastructure.Abstractions.AI.Models;
using MediaFileClassifier.Infrastructure.Abstractions.Settings;
using MediaFileClassifier.Testing.AI;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Tests.Commands;
using MediaFileClassifier.Ui.ViewModels.Models;
using MediaFileClassifier.UseCases.Models.DeleteModel;
using MediaFileClassifier.UseCases.Models.DownloadModel;
using MediaFileClassifier.UseCases.Models.GetModels;
using MediaFileClassifier.UseCases.Models.GetModelUsage;
using MediaFileClassifier.UseCases.Models.ImportModel;
using MediaFileClassifier.UseCases.Models.Speech;
using MediaFileClassifier.UseCases.Models.VerifyModel;
using MediaFileClassifier.UseCases.Settings.SetSettingValue;

namespace MediaFileClassifier.Ui.Tests.Models;

/// <summary>
/// Tests for <see cref="ModelManagementViewModel"/> and <see cref="ModelRowViewModel"/> (E17-S08-T01): one row per
/// tier, download of the row's tier with consent, import, verification and deletion that asks first.
/// </summary>
public sealed class ModelManagementViewModelTests
{
    private readonly ModelSender sender = new();
    private readonly FakeModelDialogs dialogs = new();

    [Fact]
    public async Task Refresh_ShowsOneRowPerTier_WithItsState()
    {
        sender.Entries = [Entry("standard", installed: true), Entry("compact", installed: false)];
        var page = Create();

        await page.RefreshAsync();

        Assert.Equal(2, page.Rows.Count);
        Assert.Equal(ModelRowState.Installed, page.Rows[0].State);
        Assert.True(page.Rows[0].IsInstalledIdle);
        Assert.Equal("SigLIP 2 — Standard", page.Rows[0].Name);
        Assert.Contains("Apache-2.0", page.Rows[0].Details, StringComparison.Ordinal);
        Assert.Equal(ModelRowState.NotInstalled, page.Rows[1].State);
        Assert.True(page.Rows[1].CanDownload);
    }

    [Fact]
    public async Task Refresh_KeepsTheRowObjects_AndFollowsTheStore()
    {
        sender.Entries = [Entry("standard", installed: false)];
        var page = Create();
        await page.RefreshAsync();
        var row = page.Rows[0];

        sender.Entries = [Entry("standard", installed: true)];
        await page.RefreshAsync();

        Assert.Same(row, page.Rows[0]);
        Assert.Equal(ModelRowState.Installed, row.State);
    }

    [Fact]
    public async Task Download_Agreed_DownloadsTheRowsTier_AndShowsItInstalled()
    {
        sender.Entries = [Entry("compact", installed: false)];
        var page = Create();
        await page.RefreshAsync();
        dialogs.Agree = true;

        await page.Rows[0].DownloadCommand.ExecuteAsync(null);

        Assert.Equal("compact", sender.DownloadedTier);
        Assert.Equal("SigLIP 2 — Compact", dialogs.Offer!.DisplayName);
        Assert.Equal(ModelRowState.Installed, page.Rows[0].State);
        Assert.Equal("Installed and verified.", page.Rows[0].Status);
    }

    [Fact]
    public async Task Download_Declined_DownloadsNothing()
    {
        sender.Entries = [Entry("compact", installed: false)];
        var page = Create();
        await page.RefreshAsync();

        await page.Rows[0].DownloadCommand.ExecuteAsync(null);

        Assert.Null(sender.DownloadedTier);
        Assert.Equal(ModelRowState.NotInstalled, page.Rows[0].State);
    }

    [Fact]
    public async Task Download_HashMismatch_ShowsTheError()
    {
        sender.Entries = [Entry("standard", installed: false)];
        sender.OnDownload = () => throw new ModelDownloadException(ModelDownloadFailure.HashMismatch, "detail");
        var page = Create();
        await page.RefreshAsync();
        dialogs.Agree = true;

        await page.Rows[0].DownloadCommand.ExecuteAsync(null);

        Assert.True(page.Rows[0].IsError);
        Assert.Contains("damaged", page.Rows[0].Status, StringComparison.Ordinal);
        Assert.Equal("detail", page.Rows[0].ErrorDetail);
        Assert.True(page.Rows[0].CanDownload);
    }

    [Fact]
    public async Task Import_SendsThePickedFilesForTheRowsPurpose()
    {
        sender.Entries = [Entry("standard", installed: false)];
        var page = Create();
        await page.RefreshAsync();
        dialogs.Picked = [@"C:\m\vision_model.onnx", @"C:\m\text_model.onnx"];

        await page.Rows[0].ImportCommand.ExecuteAsync(null);

        Assert.Equal(dialogs.Picked, sender.ImportedPaths);
        Assert.Equal(ModelRowState.Installed, page.Rows[0].State);
    }

    [Theory]
    [InlineData(false, "Verified: the files are intact.")]
    [InlineData(true, "Verification failed")]
    public async Task Verify_ShowsTheResult(bool damaged, string status)
    {
        sender.Entries = [Entry("standard", installed: true)];
        sender.Problems = damaged ? ["vision_model.onnx: hash mismatch"] : [];
        var page = Create();
        await page.RefreshAsync();

        await page.Rows[0].VerifyCommand.ExecuteAsync(null);

        Assert.StartsWith(status, page.Rows[0].Status, StringComparison.Ordinal);
        Assert.Equal(damaged, page.Rows[0].IsError);
        Assert.Equal(ModelRowState.Installed, page.Rows[0].State);
        Assert.Equal(damaged ? "vision_model.onnx: hash mismatch" : null, page.Rows[0].ErrorDetail);
    }

    [Fact]
    public async Task Delete_AsksFirst_NamingTheLibraries_AndOnlyDeletesWhenConfirmed()
    {
        sender.Entries = [Entry("standard", installed: true)];
        sender.Using = [@"C:\Libraries\Photos.mfclib"];
        var page = Create();
        await page.RefreshAsync();
        var row = page.Rows[0];

        await row.DeleteCommand.ExecuteAsync(null);

        Assert.Equal(ModelRowState.ConfirmingDelete, row.State);
        Assert.Contains("Photos.mfclib", row.DeleteQuestion, StringComparison.Ordinal);
        Assert.Null(sender.Deleted);

        row.CancelDeleteCommand.Execute(null);
        Assert.Equal(ModelRowState.Installed, row.State);
        Assert.Null(sender.Deleted);

        await row.DeleteCommand.ExecuteAsync(null);
        await row.ConfirmDeleteCommand.ExecuteAsync(null);

        Assert.Equal(new DeleteModelCommand("siglip2", "1.0", "standard", Confirmed: true), sender.Deleted);
        Assert.Equal(ModelRowState.NotInstalled, row.State);
    }

    [Fact]
    public async Task Delete_InUse_ShowsTheErrorAndKeepsTheModel()
    {
        sender.Entries = [Entry("standard", installed: true)];
        sender.OnDelete = () => throw new ModelStoreException("in use");
        var page = Create();
        await page.RefreshAsync();

        await page.Rows[0].DeleteCommand.ExecuteAsync(null);
        await page.Rows[0].ConfirmDeleteCommand.ExecuteAsync(null);

        Assert.True(page.Rows[0].IsError);
        Assert.Equal(ModelRowState.Installed, page.Rows[0].State);
    }

    [Fact]
    public async Task Refresh_WhisperSizesGoToTheirOwnGroup_WithTheSizeInUseAndTheRecommendedOne()
    {
        sender.Entries = [Entry("standard", installed: true), Whisper("tiny", installed: true), Whisper("small", installed: true), Whisper("medium", installed: false)];
        sender.Speech = new SpeechModelState("whisper-small", "whisper-small", 0);
        var page = Create();

        await page.RefreshAsync();

        Assert.Single(page.Rows);
        Assert.Equal(["Whisper Tiny", "Whisper Small", "Whisper Medium"], page.SpeechRows.Select(row => row.Name));
        Assert.Equal([false, true, false], page.SpeechRows.Select(row => row.IsInUse));
        Assert.Equal([false, true, false], page.SpeechRows.Select(row => row.IsRecommended));
        Assert.Equal([true, true, false], page.SpeechRows.Select(row => row.CanSelect));
        Assert.Equal([true, false, false], page.SpeechRows.Select(row => row.CanUse));
        Assert.Equal("Speech model in use: Whisper Small", page.SpeechSummary);
        Assert.False(page.HasOtherModelVideos);
        Assert.Equal("Balanced", page.SpeechRows[1].Hint);
    }

    [Fact]
    public async Task Refresh_NoSpeechSizeInUse_SaysSo()
    {
        sender.Entries = [Whisper("small", installed: false)];
        sender.Speech = new SpeechModelState("whisper-small", "whisper-small", 0);
        var page = Create();

        await page.RefreshAsync();

        Assert.False(page.SpeechRows[0].IsInUse);
        Assert.Equal("No speech model is in use.", page.SpeechSummary);
    }

    [Fact]
    public async Task Use_InstalledSize_StoresItAndMovesTheRadio()
    {
        sender.Entries = [Whisper("tiny", installed: true), Whisper("small", installed: true)];
        sender.Speech = new SpeechModelState("whisper-small", "whisper-small", 0);
        var page = Create();
        await page.RefreshAsync();
        sender.OnSetSetting = (setting, value) => sender.Speech = new SpeechModelState((string)value, "whisper-small", 3);

        page.SpeechRows[0].UseCommand.Execute(null);
        await TestWait.UntilAsync(() => page.SpeechRows[0].IsInUse, () => "page.SpeechRows[0].IsInUse");

        Assert.Equal((SpeechSettings.Model, "whisper-tiny"), sender.SetSetting);
        Assert.False(page.SpeechRows[1].IsInUse);
        Assert.Equal("3 videos were transcribed with a different model.", page.OtherModelText);
    }

    [Fact]
    public async Task Use_SizeThatIsNotInstalled_DoesNothing()
    {
        sender.Entries = [Whisper("tiny", installed: false)];
        var page = Create();
        await page.RefreshAsync();

        page.SpeechRows[0].UseCommand.Execute(null);
        await Task.Yield();

        Assert.Null(sender.SetSetting);
    }

    [Theory]
    [InlineData(1, "1 video was transcribed with a different model.")]
    [InlineData(12, "12 videos were transcribed with a different model.")]
    public async Task Refresh_VideosOfAnotherSize_OfferToTranscribeThemAgain(int count, string text)
    {
        sender.Entries = [Whisper("small", installed: true)];
        sender.Speech = new SpeechModelState("whisper-small", "whisper-small", count);
        var page = Create();

        await page.RefreshAsync();

        Assert.True(page.HasOtherModelVideos);
        Assert.Equal(text, page.OtherModelText);
    }

    [Fact]
    public async Task Retranscribe_QueuesTheVideosAndHidesTheOffer_AndLaterOnlyHidesIt()
    {
        sender.Entries = [Whisper("small", installed: true)];
        sender.Speech = new SpeechModelState("whisper-small", "whisper-small", 2);
        var page = Create();
        await page.RefreshAsync();

        page.HideRetranscribeCommand.Execute(null);

        Assert.False(page.HasOtherModelVideos);
        Assert.False(sender.Retranscribed);

        sender.Speech = new SpeechModelState("whisper-small", "whisper-small", 2);
        await page.RefreshAsync();
        await page.RetranscribeCommand.ExecuteAsync(null);

        Assert.True(sender.Retranscribed);
        Assert.False(page.HasOtherModelVideos);
    }

    [Fact]
    public async Task Delete_SizeInUse_AddsTheWarning()
    {
        sender.Entries = [Whisper("small", installed: true)];
        sender.Speech = new SpeechModelState("whisper-small", "whisper-small", 0);
        var page = Create();
        await page.RefreshAsync();

        await page.SpeechRows[0].DeleteCommand.ExecuteAsync(null);

        Assert.Contains("Transcription stops until you pick another speech model.", page.SpeechRows[0].DeleteQuestion, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Download_WhisperSize_DownloadsThatSizeNotThePurposesDefault()
    {
        sender.Entries = [Whisper("medium", installed: false)];
        var page = Create();
        await page.RefreshAsync();
        dialogs.Agree = true;

        await page.SpeechRows[0].DownloadCommand.ExecuteAsync(null);

        Assert.Equal("whisper-medium", sender.DownloadedModel);
    }

    private static ModelListEntry Whisper(string size, bool installed) => new(
        $"whisper-{size}",
        "1.0",
        "standard",
        $"Whisper {CultureInfo.InvariantCulture.TextInfo.ToTitleCase(size)}",
        "Standard",
        "fp16",
        487_601_967,
        "MIT",
        new Uri("https://example.com/license"),
        new Uri("https://example.com/whisper"),
        ModelPurpose.Transcription,
        IsDefaultTier: true,
        installed ? DateTimeOffset.UnixEpoch : null);

    private static ModelListEntry Entry(string tier, bool installed) => new(
        "siglip2",
        "1.0",
        tier,
        "SigLIP 2",
        CultureInfo.InvariantCulture.TextInfo.ToTitleCase(tier),
        "fp32",
        1_505_702_732,
        "Apache-2.0",
        new Uri("https://example.com/license"),
        new Uri("https://example.com/siglip2"),
        ModelPurpose.Embedding,
        IsDefaultTier: tier == "standard",
        installed ? DateTimeOffset.UnixEpoch : null);

    [Fact]
    public async Task OpenFolder_OpensTheModelStoreFolder()
    {
        var launcher = new FakeFolderLauncher();
        var store = new InMemoryModelStore();
        using var viewModel = new ModelManagementViewModel(sender, dialogs, TestLocalizer.EnUs(), store: store, folderLauncher: launcher);

        Assert.True(viewModel.CanOpenFolder);
        await viewModel.OpenFolderCommand.ExecuteAsync(null);

        Assert.Equal([store.RootDirectory], launcher.Opened);
    }

    [Fact]
    public void OpenFolder_IsUnavailableWithoutAStoreOrLauncher()
    {
        using var withoutStore = new ModelManagementViewModel(sender, dialogs, TestLocalizer.EnUs(), folderLauncher: new FakeFolderLauncher());
        using var withoutLauncher = new ModelManagementViewModel(sender, dialogs, TestLocalizer.EnUs(), store: new InMemoryModelStore());

        Assert.False(withoutStore.CanOpenFolder);
        Assert.False(withoutStore.OpenFolderCommand.CanExecute(null));
        Assert.False(withoutLauncher.CanOpenFolder);
    }

    private ModelManagementViewModel Create() =>
        new(sender, dialogs, TestLocalizer.EnUs());

    /// <summary>
    /// Answers the model use cases.
    /// </summary>
    private sealed class ModelSender : FakeSender
    {
        public IReadOnlyList<ModelListEntry> Entries { get; set; } = [];

        public IReadOnlyList<string> Problems { get; set; } = [];

        public IReadOnlyList<string> Using { get; set; } = [];

        public string? DownloadedTier { get; private set; }

        public string? DownloadedModel { get; private set; }

        public SpeechModelState Speech { get; set; } = new(null, "whisper-small", 0);

        public Action<SettingDefinition, object> OnSetSetting { get; set; } = (_, _) => { };

        public (SettingDefinition Setting, object Value)? SetSetting { get; private set; }

        public bool Retranscribed { get; private set; }

        public IReadOnlyList<string>? ImportedPaths { get; private set; }

        public DeleteModelCommand? Deleted { get; private set; }

        public Action OnDownload { get; set; } = () => { };

        public Action OnDelete { get; set; } = () => { };

        protected override object? Handle(object request)
        {
            object? response;
            switch (request)
            {
                case GetModelsQuery:
                    response = Entries;
                    break;
                case DownloadModelCommand download:
                    OnDownload();
                    DownloadedTier = download.TierId;
                    DownloadedModel = download.ModelId;
                    response = null;
                    break;
                case GetSpeechModelStateQuery:
                    response = Speech;
                    break;
                case SetSettingValueCommand set:
                    SetSetting = (set.Setting, set.Value);
                    OnSetSetting(set.Setting, set.Value);
                    response = new SetSettingValueResult(null);
                    break;
                case RetranscribeVideosCommand:
                    Retranscribed = true;
                    response = new UseCases.Analysis.AnalyzeScope.AnalyzeScopeResult(null, 2);
                    break;
                case ImportModelCommand import:
                    ImportedPaths = import.Paths;
                    response = null;
                    break;
                case VerifyModelCommand:
                    response = Problems;
                    break;
                case GetModelUsageQuery:
                    response = Using;
                    break;
                case DeleteModelCommand delete:
                    OnDelete();
                    Deleted = delete;
                    response = new ModelDeletionResult(Deleted: true, Using);
                    break;
                default:
                    throw new NotSupportedException(request.GetType().Name);
            }

            return response;
        }
    }
}
