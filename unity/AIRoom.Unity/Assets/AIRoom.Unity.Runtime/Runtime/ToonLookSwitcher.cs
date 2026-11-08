using UnityEngine;

namespace AIRoom.Unity
{
    /// <summary>Switches the shared toon look at runtime with 1/2/3.</summary>
    public sealed class ToonLookSwitcher : MonoBehaviour
    {
        public ToonLookApplier applier;
        public string[] presets =
        {
            "Looks/warm_studio",
            "Looks/night_window",
            "Looks/morning_soft"
        };
        public KeyCode[] keys =
        {
            KeyCode.Alpha1,
            KeyCode.Alpha2,
            KeyCode.Alpha3
        };

        private void Start()
        {
            Apply(0);
        }

        private void Update()
        {
            int count = Mathf.Min(presets.Length, keys.Length);
            for (int i = 0; i < count; i++)
            {
                if (Input.GetKeyDown(keys[i]))
                {
                    Apply(i);
                }
            }
        }

        public void Apply(int index)
        {
            if (applier == null) applier = GetComponent<ToonLookApplier>();
            if (applier == null || index < 0 || index >= presets.Length) return;

            TextAsset asset = Resources.Load<TextAsset>(presets[index]);
            if (asset == null) return;

            LookProfile profile = LookProfile.FromJson(asset.text);
            if (profile == null) return;

            applier.Apply(profile);
        }
    }
}
