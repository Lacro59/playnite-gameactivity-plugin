using System.Windows.Media;

namespace GameActivity.Services
{
    /// <summary>
    /// Shared categorical palette for GameActivity charts.
    /// Games (and other named entities) resolve to a stable brush via name hash so the Gantt,
    /// pie, and matching bars use the same colour for the same name.
    /// </summary>
    public static class ChartCategoricalColors
    {
        private static readonly Brush[] Palette = CreatePalette();

        /// <summary>Number of distinct colours in the shared palette.</summary>
        public static int Count
        {
            get { return Palette.Length; }
        }

        /// <summary>
        /// Returns a frozen palette brush by index (wraps with modulo).
        /// Used for sequential series (e.g. provider comparison legend).
        /// </summary>
        /// <param name="index">Zero-based index; negative values wrap.</param>
        /// <returns>A non-null frozen brush.</returns>
        public static Brush GetByIndex(int index)
        {
            int length = Palette.Length;
            int i = index % length;
            if (i < 0)
            {
                i += length;
            }

            return Palette[i];
        }

        /// <summary>
        /// Returns a frozen palette brush that is stable for <paramref name="name"/>
        /// (same name → same colour across Gantt, pie, and bars).
        /// </summary>
        /// <param name="name">Entity display name (game, genre, tag, …); may be null or empty.</param>
        /// <returns>A non-null frozen <see cref="SolidColorBrush"/>.</returns>
        public static SolidColorBrush GetStableBrush(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return (SolidColorBrush)GetByIndex(0);
            }

            int hash = GetStableHash(name);
            int index = hash & int.MaxValue;
            return (SolidColorBrush)GetByIndex(index);
        }

        private static Brush[] CreatePalette()
        {
            // Tableau-style categorical set (same colours previously used by the pie fallback).
            Color[] colors =
            {
                Color.FromRgb(0x4E, 0x79, 0xA7),
                Color.FromRgb(0xF2, 0x8E, 0x2B),
                Color.FromRgb(0xE1, 0x57, 0x59),
                Color.FromRgb(0x76, 0xB7, 0xB2),
                Color.FromRgb(0x59, 0xA1, 0x4F),
                Color.FromRgb(0xED, 0xC9, 0x48),
                Color.FromRgb(0xB0, 0x7A, 0xA1),
                Color.FromRgb(0xFF, 0x9D, 0xA7),
                Color.FromRgb(0x9C, 0x75, 0x5F),
                Color.FromRgb(0xBA, 0xB0, 0xAC),
                Color.FromRgb(0x86, 0xBC, 0xB6),
                Color.FromRgb(0xD3, 0x72, 0x95)
            };

            Brush[] brushes = new Brush[colors.Length];
            for (int i = 0; i < colors.Length; i++)
            {
                SolidColorBrush brush = new SolidColorBrush(colors[i]);
                brush.Freeze();
                brushes[i] = brush;
            }

            return brushes;
        }

        /// <summary>FNV-1a 32-bit hash — colour distribution only, not cryptographic.</summary>
        private static int GetStableHash(string name)
        {
            unchecked
            {
                int hash = (int)2166136261;
                for (int i = 0; i < name.Length; i++)
                {
                    hash ^= name[i];
                    hash *= 16777619;
                }

                return hash;
            }
        }
    }
}
