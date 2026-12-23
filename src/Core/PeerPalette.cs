using UnityEngine;

namespace ClimbTogether
{
    public static class PeerPalette
    {
        private static readonly Color[] Colors =
        {
            new Color(0.25f, 0.85f, 1f),
            new Color(1f, 0.6f, 0.15f),
            new Color(0.45f, 1f, 0.35f),
            new Color(1f, 0.35f, 0.85f),
            new Color(1f, 0.95f, 0.3f),
            new Color(0.65f, 0.5f, 1f),
        };

        public static Color Of(int peer) => Colors[((peer % Colors.Length) + Colors.Length) % Colors.Length];
    }
}
