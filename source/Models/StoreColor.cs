using System;
using System.Windows.Media;

namespace GameActivity.Models
{
    /// <summary>
    /// Whether a <see cref="StoreColor"/> entry maps to a Playnite Source or Platform.
    /// </summary>
    public enum StoreColorKind
    {
        /// <summary>Kind not resolved yet (legacy settings before Kind was persisted).</summary>
        Unknown = 0,

        /// <summary>Playnite game Source.</summary>
        Source = 1,

        /// <summary>Playnite Platform.</summary>
        Platform = 2
    }

    /// <summary>
    /// Chart color association for a Source or Platform display name.
    /// </summary>
    public class StoreColor
    {
        /// <summary>Playnite Source or Platform id.</summary>
        public Guid Id { get; set; }

        /// <summary>Display name used for charts and custom icon file stems.</summary>
        public string Name { get; set; }

        /// <summary>Brush used for chart series / slices.</summary>
        public Brush Fill { get; set; }

        /// <summary>Source vs Platform; set at sync and migrated for legacy entries.</summary>
        public StoreColorKind Kind { get; set; }
    }
}

