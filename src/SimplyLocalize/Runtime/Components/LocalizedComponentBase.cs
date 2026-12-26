using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace SimplyLocalize.Components
{
    public abstract class LocalizedComponentBase : MonoBehaviour
    {
        [SerializeField] protected string _key;
        [SerializeField] private string _channelId;
        [SerializeField] private string _setId;
        [SerializeField] private LocalizationEntryReference _entry;
        private bool explicitBinding;
        private LocalizationSetUsage setUsage;
        private int refreshVersion;
        protected virtual LocalizationEntryKind? RequiredEntryKind => null;
        // A custom component without a declared entry kind may read any set in its channel.
        internal virtual bool ObserveSetChanges => !RequiredEntryKind.HasValue;
        internal virtual bool NeedsChannelRefresh => true;
        internal bool WaitingForSet => setUsage?.Waiting == true;
        private bool observingSets;
        private LocalizationRuntime assignedRuntime, boundRuntime;
        private Task releaseCompletion = Task.CompletedTask;
        public string Key { get => _key; set { if (_key == value) return; _key = value; RefreshIfReady(); } }
        public string ChannelId { get => _channelId; set { _channelId = value; Rebind(); } }
        public string SetId { get => _setId; set { _setId = value; Rebind(); } }
        public LocalizationEntryReference Entry { get => _entry; set { _entry = value; Rebind(); } }
        public LocalizationRuntime BoundRuntime => boundRuntime;
        public Task ReleaseCompletion => releaseCompletion;
        protected bool IsReady => boundRuntime != null && boundRuntime.IsInitialized && !boundRuntime.IsReleased;
        protected string EffectiveChannelId => _entry.IsSet ? _entry.ChannelId : string.IsNullOrEmpty(_channelId) ? boundRuntime?.MainChannelId : _channelId;
        protected string EffectiveSetId => string.IsNullOrEmpty(_setId) ? null : _setId;
        protected LocalizationChannelSnapshot Channel => IsReady ? boundRuntime.GetChannel(EffectiveChannelId) : null;
        public void Bind(LocalizationRuntime instance, string channelId = null, string setId = null)
        {
            if (instance != null && instance.IsReleased) throw new ObjectDisposedException(nameof(instance));
            explicitBinding = true; assignedRuntime = instance; _channelId = channelId; _setId = setId; Rebind();
        }
        public void UseDefaultRuntime() { explicitBinding = false; assignedRuntime = null; Rebind(); }
        protected virtual void OnEnable() { Localization.BindingChanged += GlobalChanged; Rebind(); }
        protected virtual void OnDisable() { Localization.BindingChanged -= GlobalChanged; Attach(null); }
        protected virtual void OnDestroy() { Localization.BindingChanged -= GlobalChanged; Attach(null); }
        private void GlobalChanged(LocalizationRuntime value)
        {
            if (this == null) { Localization.BindingChanged -= GlobalChanged; return; }
            if (!explicitBinding && isActiveAndEnabled) Attach(value);
        }
        private void Rebind() { if (isActiveAndEnabled) Attach(explicitBinding ? assignedRuntime : Localization.Runtime); }
        private void Attach(LocalizationRuntime value)
        {
            if (boundRuntime != null)
            {
                if (observingSets) boundRuntime.Changed -= Changed;
                else boundRuntime.ChannelsRefreshed -= Changed;
                boundRuntime.Releasing -= Closing;
            }
            ClearLocalizedValue(); boundRuntime = value != null && !value.IsReleased ? value : null;
            if (boundRuntime != null)
            {
                observingSets = ObserveSetChanges;
                if (observingSets) boundRuntime.Changed += Changed;
                else boundRuntime.ChannelsRefreshed += Changed;
                boundRuntime.Releasing += Closing;
            }
            RefreshIfReady();
        }
        private void Closing(LocalizationRuntime sender) { if (ReferenceEquals(boundRuntime, sender)) Attach(null); }
        private void Changed(LocalizationRuntime sender, IReadOnlyList<string> channels)
        { if (ReferenceEquals(boundRuntime, sender) && channels.Contains(EffectiveChannelId) && NeedsChannelRefresh) RefreshIfReady(); }
        private void RefreshIfReady()
        {
            int version = ++refreshVersion;
            bool ready = IsReady && isActiveAndEnabled;
            string set = ready && RequiredEntryKind.HasValue
                ? boundRuntime.FindDemandSet(EffectiveChannelId, EffectiveSetId, _key, _entry, RequiredEntryKind.Value) : null;
            if (set != null) setUsage ??= new LocalizationSetUsage(SetReady);
            if (setUsage != null) TrackRelease(setUsage.Bind(ready ? boundRuntime : null, EffectiveChannelId, set));
            if (!ready || refreshVersion != version) return;
            if (WaitingForSet) ClearLocalizedValue();
            else Refresh();
        }
        private void SetReady()
        {
            // An inline load completes inside Bind. Suppress the outer refresh in that case.
            ++refreshVersion;
            if (IsReady && isActiveAndEnabled) Refresh();
        }
        protected bool TryResolveText(out LocalizationTextValue value)
        {
            value = default;
            return IsReady && (_entry.IsSet ? boundRuntime.TryGetText(_entry, out value) : Channel.TryGetText(_key, out value, EffectiveSetId));
        }
        protected bool TryResolveAsset<T>(out LocalizationAssetValue value) where T : UnityEngine.Object
        {
            value = default;
            return IsReady && (_entry.IsSet ? boundRuntime.TryGetAsset<T>(_entry, out value) : Channel.TryGetAsset<T>(_key, out value, EffectiveSetId));
        }
        protected void ReleaseOwned(LocalizationSourceLease owner)
        {
            if (owner == null) return;
            TrackRelease(owner.ReleaseAsync());
        }
        private void TrackRelease(Task task)
        {
            if (task.IsCompletedSuccessfully) return;
            releaseCompletion = releaseCompletion.IsCompletedSuccessfully ? task : Task.WhenAll(releaseCompletion, task);
            Localization.Observe(task);
        }
        protected virtual void ClearLocalizedValue() { }
        public abstract void Refresh();
#if UNITY_EDITOR
        protected virtual void OnValidate() { if (Application.isPlaying && isActiveAndEnabled) Rebind(); }
#endif
    }
}
