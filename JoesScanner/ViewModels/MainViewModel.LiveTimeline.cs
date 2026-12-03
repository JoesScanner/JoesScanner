using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using JoesScanner.Models;
using JoesScanner.Services;

namespace JoesScanner.ViewModels;

public partial class MainViewModel
{
    private CancellationTokenSource? _filterClipLifetime;
    private CallItem? _filterClip;
    private bool _filterClipExplicit;

    private void RefreshLiveFilter(CallItem card)
    {
        var decision = _filterService.Evaluate(card);
        card.IsMutedByFilter = decision.IsMuted;
        if (ReferenceEquals(card, _filterClip) && !decision.CanPlay(_filterClipExplicit))
            _filterClipLifetime?.Cancel();
        if (decision.CanPresent) return;
        card.ExcludedFromLiveSession = LiveDisplayGeneration;
        Calls.Remove(card);
        if (ReferenceEquals(ActiveLiveCard, card)) ClearActiveLiveCard();
        if (AddressAlerts.Contains(card) || _hiddenAddressAlerts.Contains(card)) DismissAddressAlert(card);
    }

    // The journal owns pending playback. This bounded cache keeps original stream
    // objects available for metadata, notifications and signed audio references.
    private readonly List<CallItem> _recentObservations = [];

    // Newest presentation first. Replaying an existing card leaves it in place.
    public ObservableCollection<CallItem> Calls { get; } = [];
    internal event Action<CallItem>? LiveCardPresented;

    private IEnumerable<CallItem> KnownLiveCards() => Calls.Union(_recentObservations);

    private void RememberObservation(CallItem card)
    {
        _recentObservations.Insert(0, card);
        if (_recentObservations.Count > MaxCallsToKeep)
        {
            _recentObservations.RemoveAt(MaxCallsToKeep);
            PurgeStaleAddressAlerts();
        }
    }

    private CallItem ResolveDurableCard(DurableLiveQueue.Run durable, DurableLiveQueue.Recording row)
    {
        bool Matches(CallItem? item) => durable.MatchesCard(item, row.Id);

        var card = KnownLiveCards().FirstOrDefault(Matches);
        if (card == null)
        {
            card = Matches(_currentPlayingCall) ? _currentPlayingCall :
                Matches(_retryPlaybackCall) ? _retryPlaybackCall :
                Matches(_lastPlayedCall) ? _lastPlayedCall : null;
        }
        if (card == null)
            return row.ToCallItem(durable.Server, durable.ServerId);

        card.LiveArrivalSequence = row.ArrivalSequence;
        card.LiveAudioRevision = row.AudioRevision;
        card.LivePlaybackOwner = durable.Owner;
        if (row.Snapshot is { } snapshot && card.LiveState is { } state)
        {
            state.Observe(snapshot, 0);
            card.ApplyLiveUpdate();
        }
        return card;
    }

    // Native attempts serialize starts, but a later UI callback may run before an
    // earlier post. Drain starts in native order without holding up durable completion.
    private readonly ConcurrentQueue<(long Generation, CallItem Card, RecorderOperation? Owner)> _startedCalls = new();

    private void PresentNativeStarts()
    {
        while (_startedCalls.TryDequeue(out var start))
        {
            if (start.Generation != LiveDisplayGeneration)
                continue;
            if (start.Owner?.Token.IsCancellationRequested == true ||
                start.Owner == null && start.Card.RecordingAccess?.Protected == true)
            {
                // Stop retains played cards. A recorder or login change can revoke one.
                try { RequireCurrentRecordingAccount(start.Card); }
                catch (Exception ex)
                {
                    AppLog.DebugWriteLine(() => $"Could not verify the playback card's account ({ex.GetType().Name}).");
                    continue;
                }
            }
            PresentStartedCall(start.Card);
        }
    }

    private void PresentStartedCall(CallItem card)
    {
        RefreshLiveFilter(card);
        PresentLiveCard(card);
    }

    private void PresentAdmittedCardWhenAudioIsDeferred(CallItem card, bool admittedWhileAudioOff)
    {
        if (card.IsMutedByFilter || admittedWhileAudioOff || !AudioEnabled || ManualBacklogExemption)
            PresentLiveCard(card);
    }

    private void PresentPendingLiveCards()
    {
        foreach (var card in _recentObservations.AsEnumerable().Reverse().ToArray())
        {
            if (card.PresentedInLiveSession != LiveDisplayGeneration &&
                card.ExcludedFromLiveSession != LiveDisplayGeneration &&
                ScopeOf(card) != null && _filterService.Evaluate(card).CanPresent)
                PresentLiveCard(card);
        }
    }

    private void PresentLiveCard(CallItem card)
    {
        if (card.ExcludedFromLiveSession == LiveDisplayGeneration || card.PresentedInLiveSession == LiveDisplayGeneration)
            return;
        card.PresentedInLiveSession = LiveDisplayGeneration;
        if (RecordingIdentity.Find(Calls, card) != null)
            return;

        LiveCallDisplay.Prepend(Calls, card);
        UpdateQueueDerivedState();
        try { LiveCardPresented?.Invoke(card); }
        catch (Exception ex) { AppLog.DebugWriteLine(() => $"Live display observer failed ({ex.GetType().Name})."); }
    }
}
