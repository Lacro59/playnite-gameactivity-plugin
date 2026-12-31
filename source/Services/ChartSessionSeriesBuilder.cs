using System;
using System.Collections.Generic;
using System.Windows.Media;
using CommonPluginsControls.LiveChartsCommon;
using GameActivity.Models;
using LiveCharts;
using LiveCharts.Wpf;

namespace GameActivity.Services
{
    /// <summary>
    /// One day column in the session chart window (key + display metadata).
    /// </summary>
    public sealed class ChartSessionDaySlot
    {
        /// <summary>Day key in <c>yyyy-MM-dd</c> (local calendar day).</summary>
        public string Key { get; set; }

        /// <summary>Localized primary name used when a session is assigned to this day.</summary>
        public string DisplayName { get; set; }

        /// <summary>Relative date label when present.</summary>
        public string SecondaryName { get; set; }
    }

    /// <summary>
    /// Result of building daily session column series for <see cref="ChartSessionSeriesBuilder"/>.
    /// </summary>
    public sealed class ChartSessionSeriesBuildResult
    {
        /// <summary>LiveCharts series collection ready to assign to the chart.</summary>
        public SeriesCollection Series { get; set; }

        /// <summary>Highest session count on any single day in the window (1 when cumul).</summary>
        public int MaxSessionsPerDay { get; set; }

        /// <summary>Number of <see cref="ColumnSeries"/> added to <see cref="Series"/>.</summary>
        public int SeriesCount { get; set; }
    }

    /// <summary>
    /// Builds LiveCharts column series for daily session charts without a fixed series cap.
    /// Session-rank colours come from <see cref="ChartCategoricalColors"/>; cumul mode uses a single series.
    /// </summary>
    public static class ChartSessionSeriesBuilder
    {
        /// <summary>
        /// Assigns each session in <paramref name="activities"/> to a day column and builds column series.
        /// Series count equals the max sessions on any single day in the window
        /// (always one series when <paramref name="cumulSessions"/> is true).
        /// </summary>
        /// <param name="days">Ordered day slots for the visible window (same order as axis labels).</param>
        /// <param name="activities">Filtered activity sessions (encounter order = session rank).</param>
        /// <param name="cumulSessions">When true, sum all sessions per day into one series.</param>
        /// <param name="cumulFill">Fill brush for the cumul series (settings chart colour).</param>
        /// <returns>Series collection and counts; never null.</returns>
        public static ChartSessionSeriesBuildResult Build(
            IList<ChartSessionDaySlot> days,
            IList<Activity> activities,
            bool cumulSessions,
            Brush cumulFill)
        {
            SeriesCollection seriesCollection = new SeriesCollection();
            ChartSessionSeriesBuildResult result = new ChartSessionSeriesBuildResult
            {
                Series = seriesCollection,
                MaxSessionsPerDay = 0,
                SeriesCount = 0
            };

            if (days == null || days.Count == 0)
            {
                return result;
            }

            int dayCount = days.Count;
            Dictionary<string, int> dayIndex = new Dictionary<string, int>(dayCount);
            for (int i = 0; i < dayCount; i++)
            {
                ChartSessionDaySlot slot = days[i];
                if (slot == null || string.IsNullOrEmpty(slot.Key) || dayIndex.ContainsKey(slot.Key))
                {
                    continue;
                }

                dayIndex[slot.Key] = i;
            }

            List<CustomerForTime>[] sessionsPerDay = new List<CustomerForTime>[dayCount];
            for (int i = 0; i < dayCount; i++)
            {
                sessionsPerDay[i] = new List<CustomerForTime>();
            }

            if (activities != null)
            {
                for (int a = 0; a < activities.Count; a++)
                {
                    Activity activity = activities[a];
                    if (activity == null)
                    {
                        continue;
                    }

                    DateTime sessionLocal = Convert.ToDateTime(activity.DateSession).ToLocalTime();
                    string dateKey = sessionLocal.ToString("yyyy-MM-dd");
                    int index;
                    if (!dayIndex.TryGetValue(dateKey, out index))
                    {
                        continue;
                    }

                    ChartSessionDaySlot day = days[index];
                    string displayName = day != null && !string.IsNullOrEmpty(day.DisplayName)
                        ? day.DisplayName
                        : dateKey;
                    string secondaryName = day != null ? day.SecondaryName : null;

                    if (cumulSessions)
                    {
                        if (sessionsPerDay[index].Count == 0)
                        {
                            sessionsPerDay[index].Add(new CustomerForTime
                            {
                                Name = displayName,
                                SecondaryName = secondaryName,
                                Values = (long)activity.ElapsedSeconds,
                                SessionDate = sessionLocal
                            });
                        }
                        else
                        {
                            CustomerForTime existing = sessionsPerDay[index][0];
                            existing.Values += (long)activity.ElapsedSeconds;
                            existing.SessionDate = sessionLocal;
                        }
                    }
                    else
                    {
                        sessionsPerDay[index].Add(new CustomerForTime
                        {
                            Name = displayName,
                            SecondaryName = secondaryName,
                            Values = (long)activity.ElapsedSeconds,
                            SessionDate = sessionLocal
                        });
                    }
                }
            }

            int maxSessions = 0;
            for (int i = 0; i < dayCount; i++)
            {
                int count = sessionsPerDay[i].Count;
                if (count > maxSessions)
                {
                    maxSessions = count;
                }
            }

            result.MaxSessionsPerDay = maxSessions;

            if (maxSessions == 0)
            {
                ChartValues<CustomerForTime> emptySeries = CreatePlaceholderSeries(days);
                seriesCollection.Add(CreateColumnSeries(
                    0,
                    emptySeries,
                    cumulSessions,
                    cumulFill));
                result.SeriesCount = 1;
                return result;
            }

            bool[] rankHasData = new bool[maxSessions];
            List<ChartValues<CustomerForTime>> seriesValues = new List<ChartValues<CustomerForTime>>(maxSessions);

            for (int rank = 0; rank < maxSessions; rank++)
            {
                ChartValues<CustomerForTime> values = new ChartValues<CustomerForTime>();
                for (int d = 0; d < dayCount; d++)
                {
                    ChartSessionDaySlot day = days[d];
                    string key = day != null ? day.Key : string.Empty;
                    string secondary = day != null ? day.SecondaryName : null;

                    if (rank < sessionsPerDay[d].Count)
                    {
                        values.Add(sessionsPerDay[d][rank]);
                        rankHasData[rank] = true;
                    }
                    else
                    {
                        values.Add(new CustomerForTime
                        {
                            Name = key,
                            SecondaryName = secondary,
                            Values = 0,
                            HideIsZero = true
                        });
                    }
                }

                seriesValues.Add(values);
            }

            for (int rank = 0; rank < maxSessions; rank++)
            {
                if (rank > 0 && !rankHasData[rank])
                {
                    continue;
                }

                seriesCollection.Add(CreateColumnSeries(
                    rank,
                    seriesValues[rank],
                    cumulSessions,
                    cumulFill));
            }

            result.SeriesCount = seriesCollection.Count;
            return result;
        }

        private static ChartValues<CustomerForTime> CreatePlaceholderSeries(IList<ChartSessionDaySlot> days)
        {
            ChartValues<CustomerForTime> values = new ChartValues<CustomerForTime>();
            for (int i = 0; i < days.Count; i++)
            {
                ChartSessionDaySlot day = days[i];
                values.Add(new CustomerForTime
                {
                    Name = day != null ? day.Key : string.Empty,
                    SecondaryName = day != null ? day.SecondaryName : null,
                    Values = 0,
                    HideIsZero = true
                });
            }

            return values;
        }

        private static ColumnSeries CreateColumnSeries(
            int rank,
            ChartValues<CustomerForTime> values,
            bool cumulSessions,
            Brush cumulFill)
        {
            Brush fill = cumulSessions
                ? cumulFill
                : ChartCategoricalColors.GetByIndex(rank);

            return new ColumnSeries
            {
                Title = (rank + 1).ToString(),
                Values = values,
                Fill = fill
            };
        }
    }
}
