using System.Globalization;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using MediaFileClassifier.Domain.Metadata;
using MediaFileClassifier.Infrastructure.Abstractions.Libraries;
using MediaFileClassifier.Infrastructure.Abstractions.Repositories;
using MediaFileClassifier.Testing.Settings;
using MediaFileClassifier.Testing.Timing;
using MediaFileClassifier.Testing.UseCases;
using MediaFileClassifier.Ui.Tags;
using MediaFileClassifier.Ui.ViewModels.Tags;
using MediaFileClassifier.Ui.Views.Tags;
using MediaFileClassifier.UseCases.Tags.GetTagOverview;

namespace MediaFileClassifier.Ui.Tests.Tags;

/// <summary>
/// The Tags page in a window, over a fake overview and a library whose items can be said to have changed.
/// </summary>
internal sealed class TagsTestBed : IDisposable
{
    public TagsTestBed(params TagUsage[] tags)
    {
        Sender = new OverviewSender { Tags = tags };
        Library = DispatchProxy.Create<IOpenLibrary, LibraryProxy>();
        var items = DispatchProxy.Create<IMediaItemRepository, ItemsProxy>();
        ((LibraryProxy)(object)Library).Items = items;
        Items = (ItemsProxy)(object)items;
        Settings = new InMemorySettingsStore { IsLibraryOpen = true };
        Model = new TagsViewModel(Sender, new Session(Library), TestLocalizer.EnUs(), Navigator, Settings, Clock);
        View = new TagsView { DataContext = Model };
        Window = new Window { Content = View, Width = 900, Height = 600 };
    }

    public ManualClock Clock { get; } = new();

    public OverviewSender Sender { get; }

    public IOpenLibrary Library { get; }

    public ItemsProxy Items { get; }

    public InMemorySettingsStore Settings { get; }

    public RecordingNavigator Navigator { get; } = new();

    public TagsViewModel Model { get; }

    public TagsView View { get; }

    public Window Window { get; }

    public static TagUsage Tag(string name, int items, int ai = 0, int user = 0, int file = 0, string? other = null) =>
        new(TagName.From(name), other, new TagCounts(items, ai, user, file));

    public T Find<T>(string name)
        where T : Control => View.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    public async Task ShowAsync()
    {
        Window.Show();
        await Model.ActivateAsync();
        Dispatcher.UIThread.RunJobs();
    }

    public string[] Names() => [.. Model.Rows.Select(row => row.Name)];

    public void Dispose()
    {
        Window.Close();
        Model.Dispose();
    }

    internal sealed class OverviewSender : FakeSender
    {
        public IReadOnlyList<TagUsage> Tags { get; set; } = [];

        public Exception? Error { get; set; }

        public int Reads { get; private set; }

        protected override object? Handle(object request)
        {
            if (request is GetTagOverviewQuery)
            {
                Reads++;
                return Error is null ? Tags : throw Error;
            }

            return base.Handle(request);
        }
    }

    internal sealed class RecordingNavigator : ITagItemsNavigator
    {
        public List<string> Shown { get; } = [];

        public void ShowItems(TagName tag) => Shown.Add(tag.Value.ToString(CultureInfo.InvariantCulture));

        public int ChangesShown { get; private set; }

        public void ShowChanges() => ChangesShown++;
    }

    private sealed class Session(IOpenLibrary library) : ILibrarySession
    {
        public event EventHandler? CurrentChanged
        {
            add { }
            remove { }
        }

        public IOpenLibrary? Current => library;

        public Task SetCurrentAsync(IOpenLibrary? next) => Task.CompletedTask;
    }

    internal class LibraryProxy : DispatchProxy
    {
        public IMediaItemRepository? Items { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == "get_Items" ? Items : throw new NotSupportedException(targetMethod?.Name);
    }

    internal class ItemsProxy : DispatchProxy
    {
        private EventHandler? changed;

        public bool IsFollowed => changed is not null;

        public void RaiseChanged() => changed?.Invoke(this, EventArgs.Empty);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "add_Changed":
                    changed += (EventHandler)args![0]!;
                    return null;
                case "remove_Changed":
                    changed -= (EventHandler)args![0]!;
                    return null;
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }
}
