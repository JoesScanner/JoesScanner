using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using JoesScanner.Models;

namespace JoesScanner.ViewModels;

// Separate panes contain references to the canonical Live cards. The display
// has no connection, playback lease, or queue state.
internal sealed class LiveCallDisplay(ObservableCollection<CallItem> calls, bool separate = false,
    Func<CallItem, bool>? favorite = null)
{
    private readonly Dictionary<Guid, ServerProjection> _projections = [];
    private CallItem? _automatic;
    private readonly ServerProjection _combined = new(calls);
    internal ReadOnlyObservableCollection<CallItem> CombinedCards => _combined.Cards;
    private CallItem? _manualCard;
    private HashSet<CallItem>? _cardsAtSelection;

    internal void PinAutomatic(CallItem? active, CallItem? manualCard = null)
    {
        if (ReferenceEquals(active, _automatic) && ReferenceEquals(manualCard, _manualCard)) return;
        if (!ReferenceEquals(manualCard, _manualCard))
        {
            _manualCard = manualCard;
            _cardsAtSelection = manualCard == null ? null : calls.ToHashSet();
        }
        _automatic = active;
        ReconcileProjections();
        RefreshFavorites();
    }

    private readonly ServerProjection _favorites = new([]);
    private readonly HashSet<CallItem> _observedCards = [];
    private Guid[] _servers = [];
    private bool _observing;

    internal const int CardLimit = 500;
    internal const double PanelMinimumWidth = 310;
    internal const double PanelSpacing = 8;
    internal ObservableCollection<CallItem> Combined => calls;
    internal ReadOnlyObservableCollection<CallItem> Favorites => _favorites.Cards;
    internal LiveReadingState CombinedReader => _combined.Reader;
    internal LiveReadingState FavoritesReader => _favorites.Reader;
    internal IReadOnlyList<Guid> Servers => _servers;
    internal bool Separate { get; private set; } = separate;
    internal Guid? SelectedServer { get; private set; }

    internal void SetSeparate(bool value) => Separate = value;

    internal void SetServers(IEnumerable<Guid> enabled)
    {
        var servers = enabled.ToArray();
        if (SelectedServer is not { } selected || !servers.Contains(selected))
        {
            var previous = SelectedServer is { } removed ? Array.IndexOf(_servers, removed) : 0;
            SelectedServer = servers.Length == 0 ? null : servers[Math.Clamp(previous, 0, servers.Length - 1)];
        }
        _servers = servers;
        RefreshFavorites();
    }

    internal bool Select(Guid server)
    {
        if (!_servers.Contains(server) || SelectedServer == server)
            return false;
        SelectedServer = server;
        return true;
    }

    internal bool MoveSelection(int direction)
    {
        if (SelectedServer is not { } selected || direction is not (-1 or 1))
            return false;
        var next = Array.IndexOf(_servers, selected) + direction;
        return next >= 0 && next < _servers.Length && Select(_servers[next]);
    }

    internal Guid[] VisibleServers(double width, bool sideBySide)
    {
        if (!Separate || SelectedServer is not { } selected || _servers.Length == 0)
            return [];

        var fits = sideBySide && double.IsFinite(width) && width > 0
            ? (int)Math.Min(_servers.Length, (width + PanelSpacing) / (PanelMinimumWidth + PanelSpacing))
            : 1;
        var count = Math.Max(1, fits);
        var first = Math.Min(Array.IndexOf(_servers, selected), _servers.Length - count);
        return _servers.AsSpan(first, count).ToArray();
    }

    internal ReadOnlyObservableCollection<CallItem> ForServer(Guid id) => GetProjection(id).Cards;
    internal LiveReadingState ReaderForServer(Guid id) => GetProjection(id).Reader;

    private ServerProjection GetProjection(Guid id)
    {
        if (!_projections.TryGetValue(id, out var projection))
        {
            projection = new ServerProjection(calls.Where(call => call.ServerId == id));
            _projections.Add(id, projection);
            Reconcile(projection, calls.Where(card => card.ServerId == id), PinFor(_automatic, recorder: id), PinFor(_manualCard, recorder: id));
        }
        return projection;
    }

    internal void ForgetServer(Guid id) => _projections.Remove(id);

    internal CallItem? PinFor(CallItem? active, Guid? recorder = null, bool favoritesOnly = false)
    {
        if (active == null)
            return null;
        if (recorder is { } id && (active.ServerId != id || !_servers.Contains(id)))
            return null;
        if (favoritesOnly && (active.ServerId is not { } server || !_servers.Contains(server) || favorite?.Invoke(active) != true))
            return null;
        return active;
    }

    internal void RecordVisibleAdmission(CallItem card)
    {
        if (!calls.Contains(card))
            return;
        CombinedReader.RecordAdmission(card);
        if (_favorites.Items.Contains(card))
            FavoritesReader.RecordAdmission(card);
        if (card.ServerId is { } id && _projections.TryGetValue(id, out var projection))
            projection.Reader.RecordAdmission(card);
    }

    internal void ResetReaders()
    {
        CombinedReader.FollowLatest();
        FavoritesReader.FollowLatest();
        foreach (var projection in _projections.Values)
            projection.Reader.FollowLatest();
    }

    internal void Observe()
    {
        if (_observing)
            return;
        _observing = true;
        calls.CollectionChanged += OnCallsChanged;
        CombinedReader.RetainVisibleAdmissions();
        ReconcileProjections();
        ObserveFavoriteCards();
        RefreshFavorites();
    }

    internal void Detach()
    {
        if (!_observing)
            return;
        _observing = false;
        calls.CollectionChanged -= OnCallsChanged;
        foreach (var card in _observedCards)
            card.PropertyChanged -= OnFavoriteMetadataChanged;
        _observedCards.Clear();
    }

    private void ObserveFavoriteCards()
    {
        if (favorite == null || !_observing)
            return;
        foreach (var old in _observedCards.Except(calls).ToArray())
        {
            old.PropertyChanged -= OnFavoriteMetadataChanged;
            _observedCards.Remove(old);
        }
        foreach (var added in calls)
            if (_observedCards.Add(added))
                added.PropertyChanged += OnFavoriteMetadataChanged;
    }

    private void OnFavoriteMetadataChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CallItem.CardMetadata))
            RefreshFavorites();
    }

    internal void RefreshFavorites()
    {
        if (favorite == null)
            return;
        var valid = new List<CallItem>();
        foreach (var card in calls)
        {
            var saved = favorite(card);
            card.SetFavorite(saved);
            if (saved && card.ServerId is { } id && _servers.Contains(id))
                valid.Add(card);
        }

        Reconcile(_favorites, valid, PinFor(_automatic, favoritesOnly: true), PinFor(_manualCard, favoritesOnly: true));
    }

    private void Reconcile(ServerProjection projection, IEnumerable<CallItem> source, CallItem? active, CallItem? manual = null)
    {
        var wanted = source.ToList();
        if (manual != null && !wanted.Contains(manual) && _cardsAtSelection != null)
        {
            // Keep the tapped slot relative to the cards already on screen. Later
            // arrivals go above a manual selection just as in the ordinary list.
            var index = wanted.FindIndex(_cardsAtSelection.Contains);
            if (index < 0) index = wanted.Count;
            if (index < CardLimit) wanted.Insert(index, manual);
            if (wanted.Count > CardLimit) wanted.RemoveAt(CardLimit);
        }
        if (active != null && !ReferenceEquals(active, manual))
        {
            wanted.Remove(active);
            wanted.Insert(0, active);
            if (wanted.Count > CardLimit) wanted.RemoveAt(CardLimit);
        }
        var current = projection.Items;
        var members = wanted.ToHashSet();
        for (var i = current.Count - 1; i >= 0; i--)
            if (!members.Contains(current[i]))
            {
                projection.Reader.ForgetCard(current[i]);
                current.RemoveAt(i);
            }
        // Restore a former pin with one native move, even near the 500-card limit.
        if (current.Count > 0 && wanted.IndexOf(current[0]) is var home && home > 0 &&
            wanted.Count > 1 && current.Count > 1 && ReferenceEquals(current[1], wanted[0]))
            current.Move(0, Math.Min(home, current.Count - 1));
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < current.Count && ReferenceEquals(current[i], wanted[i])) continue;
            var previous = current.IndexOf(wanted[i]);
            if (previous >= 0) current.Move(previous, i);
            else current.Insert(i, wanted[i]);
        }
        projection.Reader.RefreshBookmark();
    }

    private void ReconcileProjections()
    {
        Reconcile(_combined, calls, _automatic, _manualCard);
        foreach (var (id, projection) in _projections)
            Reconcile(projection, calls.Where(card => card.ServerId == id), PinFor(_automatic, recorder: id), PinFor(_manualCard, recorder: id));
    }

    private void OnCallsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset) ResetReaders();
        ReconcileProjections();
        ObserveFavoriteCards();
        RefreshFavorites();
    }

    // This only evicts a display reference. The durable queue, including rows
    // without visible cards, retains its own lifetime and arrival order.
    internal static bool InsertCard(ObservableCollection<CallItem> visible, CallItem card, int index, CallItem? playing)
    {
        if (index >= CardLimit || visible.Contains(card))
            return false;
        if (visible.Count == CardLimit)
        {
            var oldest = visible.Count - 1;
            if (ReferenceEquals(visible[oldest], playing))
                oldest--;
            if (index > oldest)
                return false;
            visible.RemoveAt(oldest);
        }
        visible.Insert(index, card);
        return true;
    }

    private sealed class ServerProjection
    {
        internal ServerProjection(IEnumerable<CallItem> source)
        {
            Items = new ObservableCollection<CallItem>(source);
            Cards = new ReadOnlyObservableCollection<CallItem>(Items);
            Reader = new(Cards);
        }

        internal ObservableCollection<CallItem> Items { get; }
        internal ReadOnlyObservableCollection<CallItem> Cards { get; }
        internal LiveReadingState Reader { get; }
    }
}
