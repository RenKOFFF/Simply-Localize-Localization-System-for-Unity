using UnityEngine;

namespace SimplyLocalize.Components
{
    /// <summary>Keeps one content set available while its chapter object is enabled.</summary>
    [AddComponentMenu("SimplyLocalize/Content Set Preloader")]
    public sealed class LocalizedContentSetScope : MonoBehaviour
    {
        [SerializeField, LocalizationId] private string _channelId;
        [SerializeField, LocalizationId] private string _setId;
        private readonly LocalizationSetUsage usage = new();

        public string ChannelId => _channelId;
        public string SetId => _setId;

        private void OnEnable()
        {
            Localization.BindingChanged += Bind;
            Bind(Localization.Runtime);
        }

        private void OnDisable()
        {
            Localization.BindingChanged -= Bind;
            Bind(null);
        }

        private void Bind(LocalizationRuntime runtime)
        {
            bool ready = runtime != null && runtime.IsInitialized && !runtime.IsReleased && !string.IsNullOrEmpty(_setId);
            Localization.Observe(usage.Bind(ready ? runtime : null, string.IsNullOrEmpty(_channelId) ? runtime?.MainChannelId : _channelId, ready ? _setId : null));
        }
    }
}
