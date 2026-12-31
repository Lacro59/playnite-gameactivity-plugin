using CommonPluginsControls.Controls;
using CommonPluginsShared;
using CommonPluginsShared.Extensions;
using GameActivity.Models;
using GameActivity.Services;
using Playnite.SDK;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameActivity.Views
{
	/// <summary>Configuration colors settings section.</summary>
	public partial class GaConfigurationSettingsSection : UserControl
	{
		private static ILogger Logger => LogManager.GetLogger();

		private GameActivityDatabase PluginDatabase => GameActivity.PluginDatabase;

		private StackPanel SpControl { get; set; }

		private ICollectionView _storeColorsView;
		private string _storeColorSearchText = string.Empty;
		private string _storeColorKindFilter = "All";

		/// <summary>Initializes a new instance of the <see cref="GaConfigurationSettingsSection"/> class.</summary>
		public GaConfigurationSettingsSection()
		{
			InitializeComponent();

			PART_SelectorColorPicker.OnlySimpleColor = true;
			PART_SelectorColorPicker.IsSimpleColor = true;
			DataContextChanged += GaConfigurationSettingsSection_DataContextChanged;
			Loaded += (_, __) => AttachStoreColorsFilter();
		}

		private void GaConfigurationSettingsSection_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
		{
			AttachStoreColorsFilter();
		}

		private void AttachStoreColorsFilter()
		{
			object itemsSource = PART_Listbox?.ItemsSource;
			if (itemsSource == null)
			{
				return;
			}

			ICollectionView view = CollectionViewSource.GetDefaultView(itemsSource);
			if (view == null)
			{
				return;
			}

			_storeColorsView = view;
			_storeColorsView.Filter = FilterStoreColor;
			_storeColorsView.Refresh();
		}

		private bool FilterStoreColor(object item)
		{
			StoreColor entry = item as StoreColor;
			if (entry == null)
			{
				return false;
			}

			if (!string.IsNullOrWhiteSpace(_storeColorSearchText)
				&& (entry.Name == null
					|| entry.Name.IndexOf(_storeColorSearchText, StringComparison.OrdinalIgnoreCase) < 0))
			{
				return false;
			}

			if (string.Equals(_storeColorKindFilter, "Source", StringComparison.OrdinalIgnoreCase)
				&& entry.Kind != StoreColorKind.Source)
			{
				return false;
			}

			if (string.Equals(_storeColorKindFilter, "Platform", StringComparison.OrdinalIgnoreCase)
				&& entry.Kind != StoreColorKind.Platform)
			{
				return false;
			}

			return true;
		}

		private void RefreshStoreColorsFilter()
		{
			if (_storeColorsView == null)
			{
				AttachStoreColorsFilter();
			}

			_storeColorsView?.Refresh();
		}

		private void PART_StoreColorSearch_TextChanged(object sender, TextChangedEventArgs e)
		{
			_storeColorSearchText = PART_StoreColorSearch?.Text ?? string.Empty;
			RefreshStoreColorsFilter();
		}

		private void PART_StoreColorKindFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			ComboBoxItem selected = PART_StoreColorKindFilter?.SelectedItem as ComboBoxItem;
			_storeColorKindFilter = selected?.Tag as string ?? "All";
			RefreshStoreColorsFilter();
		}

		private void StoreIconPreview_Loaded(object sender, RoutedEventArgs e)
		{
			Border host = sender as Border;
			if (host == null)
			{
				return;
			}

			string name = host.Tag as string;
			host.Child = CreateStoreIconPreview(name);
		}

		private static FrameworkElement CreateStoreIconPreview(string name)
		{
			SourceIconResolution resolution = SourceIconResolver.Resolve(name);
			string iconPath = resolution?.IconPath ?? string.Empty;
			string iconText = resolution?.IconText ?? string.Empty;
			bool isCompact = resolution != null && resolution.IsCompactFallback;

			if (!iconPath.IsNullOrEmpty() && File.Exists(iconPath))
			{
				try
				{
					BitmapImage bitmap = new BitmapImage();
					bitmap.BeginInit();
					bitmap.CacheOption = BitmapCacheOption.OnLoad;
					bitmap.UriSource = new Uri(iconPath, UriKind.Absolute);
					bitmap.EndInit();
					bitmap.Freeze();

					// Uniform fit inside the 28×28 host — avoids TextBlockWithIcon height override clipping tall PNGs.
					return new Image
					{
						Source = bitmap,
						Width = 28,
						Height = 28,
						Stretch = Stretch.Uniform,
						HorizontalAlignment = HorizontalAlignment.Center,
						VerticalAlignment = VerticalAlignment.Center,
						SnapsToDevicePixels = true,
						ToolTip = name
					};
				}
				catch (Exception)
				{
					// Fall through to glyph / compact.
				}
			}

			if (!iconText.IsNullOrEmpty() && !isCompact)
			{
				return new TextBlockWithIcon
				{
					Mode = TextBlockWithIconMode.IconTextOnly,
					IconText = iconText,
					Width = 28,
					Height = 28,
					HorizontalAlignment = HorizontalAlignment.Center,
					VerticalAlignment = VerticalAlignment.Center,
					FontSize = 16,
					ToolTip = name
				};
			}

			string compact = iconText.IsNullOrEmpty()
				? SourceIconResolver.GetCompactFallbackLabel(name)
				: iconText;
			return new TextBlock
			{
				Text = compact,
				Style = ResourceProvider.GetResource("BaseTextBlockStyle") as Style,
				Width = 28,
				Height = 28,
				TextAlignment = TextAlignment.Center,
				HorizontalAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center,
				FontWeight = FontWeights.SemiBold,
				ToolTip = name
			};
		}

		private void BtPickStoreIcon_Click(object sender, RoutedEventArgs e)
		{
			try
			{
				Button button = sender as Button;
				string name = button?.Tag as string;
				if (name.IsNullOrEmpty())
				{
					return;
				}

				string selectedPath = API.Instance.Dialogs.SelectFile(
					"PNG, JPG, ICO|*.png;*.jpg;*.jpeg;*.ico");
				if (selectedPath.IsNullOrEmpty())
				{
					return;
				}

				// Failure details already logged by TrySaveCustomFile (Warn).
				if (!SourceIconResolver.TrySaveCustomFile(name, selectedPath))
				{
					return;
				}

				RefreshStoreColorsFilter();
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void BtResetStoreIcon_Click(object sender, RoutedEventArgs e)
		{
			try
			{
				Button button = sender as Button;
				string name = button?.Tag as string;
				if (name.IsNullOrEmpty())
				{
					return;
				}

				bool hadCustom = !SourceIconResolver.TryFindCustomFile(name).IsNullOrEmpty();
				SourceIconResolver.TryDeleteCustomFiles(name);
				if (!hadCustom)
				{
					Common.LogDebug($"[SourceIcons][settings] resetNoFile source=\"{name}\"");
				}
				// IO failure when a custom file existed: already logged by TryDeleteCustomFiles (Warn).

				RefreshStoreColorsFilter();
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void BtPickColor_Click(object sender, RoutedEventArgs e)
		{
			try
			{
				SpControl = ((Grid)((FrameworkElement)sender).Parent).Children.OfType<StackPanel>().FirstOrDefault();

				if (SpControl.Background is SolidColorBrush brush)
				{
					Color color = brush.Color;
					PART_SelectorColorPicker.SetColors(color);
				}

				ShowColorPickerOverlay(true);
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		private void PART_ColorOK_Click(object sender, RoutedEventArgs e)
		{
			if (SpControl != null)
			{
				if (PART_SelectorColorPicker.IsSimpleColor)
				{
					Color color = PART_SelectorColorPicker.SimpleColor;
					SpControl.Background = new SolidColorBrush(color);

					if (SpControl.Tag is Guid storeColorId && storeColorId != Guid.Empty)
					{
						StoreColor match = PluginDatabase.PluginSettings.StoreColors
							?.FirstOrDefault(c => c != null && c.Id == storeColorId);
						if (match != null)
						{
							match.Fill = new SolidColorBrush(color);
						}
					}
					else if (SpControl.Tag != null)
					{
						int.TryParse(SpControl.Tag.ToString(), out int index);
						if (PluginDatabase.PluginSettings.StoreColors != null
							&& index >= 0
							&& index < PluginDatabase.PluginSettings.StoreColors.Count)
						{
							PluginDatabase.PluginSettings.StoreColors[index].Fill = new SolidColorBrush(color);
						}
					}
					else
					{
						PluginDatabase.PluginSettings.ChartColors = new SolidColorBrush(color);
					}
				}
			}
			else
			{
				Logger.Warn("[Settings][colorPicker] SpControl undefined on OK");
			}

			ShowColorPickerOverlay(false);
		}

		private void PART_ColorCancel_Click(object sender, RoutedEventArgs e)
		{
			ShowColorPickerOverlay(false);
		}

		private void BtPickChartColor_Click(object sender, RoutedEventArgs e)
		{
			try
			{
				SpControl = ((Grid)((FrameworkElement)sender).Parent).Children.OfType<StackPanel>().FirstOrDefault();

				if (SpControl.Background is SolidColorBrush brush)
				{
					Color color = brush.Color;
					PART_SelectorColorPicker.SetColors(color);
				}

				ShowColorPickerOverlay(true);
			}
			catch (Exception ex)
			{
				Common.LogError(ex, false, true, PluginDatabase.PluginName);
			}
		}

		/// <summary>
		/// Toggles the color picker overlay versus the chart color, chart options, and store list panels.
		/// </summary>
		/// <param name="showPicker">True to show the picker and hide the main panels.</param>
		private void ShowColorPickerOverlay(bool showPicker)
		{
			PART_SelectorColor.Visibility = showPicker ? Visibility.Visible : Visibility.Collapsed;
			Visibility contentVisibility = showPicker ? Visibility.Collapsed : Visibility.Visible;
			PART_ColorListContener.Visibility = contentVisibility;
			PART_ChartColor.Visibility = contentVisibility;
			if (PART_ChartOptions != null)
			{
				PART_ChartOptions.Visibility = contentVisibility;
			}
		}

		private void Button_Click(object sender, RoutedEventArgs e)
		{
			PART_Color.Background = (SolidColorBrush)new BrushConverter().ConvertFrom("#2195f2");
			PluginDatabase.PluginSettings.ChartColors = (SolidColorBrush)new BrushConverter().ConvertFrom("#2195f2");
		}
	}
}

