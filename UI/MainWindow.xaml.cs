using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using EsportsDirector.Audio;
using EsportsDirector.Core;
using EsportsDirector.Diagnostics;
using EsportsDirector.Output;
using EsportsDirector.Platform;
using EsportsDirector.UI.Flow;
using EsportsDirector.Video;
using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace EsportsDirector.UI;

public partial class MainWindow : Window, INotifyPropertyChanged, IComponentConnector, IStyleConnector
{
	private enum VideoSourceChoice
	{
		Window,
		VideoFile,
		ImageFile
	}

	private enum AudioSourceChoice
	{
		Input,
		OutputLoopback,
		WindowAudio,
		ApplicationAudio,
		AudioFile
	}

	private bool _lootMode;

	private LootControlPanel? _lootPanel;

	private bool _lootToastHooked;

	private DispatcherTimer? _lootToastTimer;

	private DirectorProject _project;

	private OutputHub? _outputHub;

	private Mp4RecorderSink? _recorder;

	private FfmpegStreamSink? _streamSink;

	private Action? _streamSinkStatusHandler;

	private bool _autoRecordOnStream = true;

	private bool _recorderAutoStarted;

	private string? _lastStreamUrl;

	private bool _lastStreamTlsVerify = true;

	private ConsoleWindow? _consoleWindow;

	private readonly DispatcherTimer _meterTimer;

	private readonly List<Guid> _subscribedSceneItems = new List<Guid>();

	private PreviewVideoSink? _previewSink;

	private OverlaySnapshot? _overlaySnapshot;

	private OverlayRenderer? _overlayRenderer;


	private DispatcherTimer? _liveCountdownTimer;

	private static readonly string[] FlowRailSteps = new string[9] { "赛前准备", "地图BP", "角色BP", "展示选点", "展示天赋", "转场", "转场视频", "游戏画面", "赛后数据" };

	private string _flowRailHalfKey = string.Empty;

	private bool _updatingFlowEditSteps;

	private bool _flowEditingAll;

	private DispatcherTimer? _openingFadeTimer;

	private long _openingFadeStartTicks;

	private bool _openingFadeCompleted;

	private string? _lastLiveStepName;

	private bool _wasShowingOpeningCountdown;

	private bool _blankScheduleOnStartupApplied;

	private string _blankScheduleBackupPath = string.Empty;

	private const double OpeningFadeMilliseconds = 500.0;

	private LiveSegment _liveCountdownSegment;

	private readonly HashSet<OverlayLayer> _overlayLayerSubscriptions = new HashSet<OverlayLayer>();

	private DispatcherTimer? _overlayFadeTimer;

	private long _overlayFadeLastTicks;

	private byte[]? _previewPixels;

	private WriteableBitmap? _previewBitmap;

	private long _previewVersion;

	private StandalonePreviewWindow? _standalonePreview;
	private StandalonePreviewAudioSink? _standalonePreviewAudio;
	private bool _holdLiveSegmentAfterSettle;

	private bool _rightOnlyMode;
	private readonly Dictionary<UIElement, Visibility> _rightOnlyChildVisibility = new();
	private readonly Dictionary<ColumnDefinition, GridLength> _rightOnlyColumnWidths = new();
	private GridLength _rightOnlyFlowColumnWidth;
	private int _rightOnlyFlowColumn;
	private int _rightOnlyFlowSpan;
	private WindowState _rightOnlyWindowState;
	private double _rightOnlyWindowWidth;
	private double _rightOnlyWindowHeight;
	private double _rightOnlyWindowLeft;
	private double _rightOnlyWindowTop;
	private double _rightOnlyWindowMinWidth;
	private double _rightOnlyWindowMinHeight;
	private Visibility _rightOnlyTopBarVisibility;
	private Visibility _rightOnlyFooterVisibility;

	private PlayerInfoWindow? _playerInfoWindow;

	private AudioFlowPlayer? _audioFlowPlayer;

	private Panel? _preMatchConfirmParent;
	private int _preMatchConfirmIndex = -1;

	private PreMatchInfo? _playerInfoBackup;

	private bool _newFlowLayout = true;

	private bool _newFlowWaiting;

	private LiveSegment _newFlowWaitSegment;

	private int _newFlowWaitStep;

	private bool _newCountdownInitialized;
	private string _newFlowWaitLabel = string.Empty;
	private int? _newFlowWaitCountdownOverride;

	private bool _newFlowWired;

	private readonly FlowLoop _flowLoop = new FlowLoop();

	private bool _flowLoopAligned;

	private bool _flowLoopInitialized;

	private string _lastFlowStepTitle = "赛前准备";

	private bool _syncingStateCard;

	private IReadOnlyList<int> _stateCardIndices = Array.Empty<int>();

	private bool _previewUpdateQueued;

	private SceneItem? _selectedItem;

	private SceneItem? _dragItem;

	private TransformHandle _dragHandle;

	private SourceTransform? _dragStartTransform;

	private Point _dragStartPoint;

	private Rectangle? _selectionBox;

	private readonly List<Rectangle> _selectionHandles = new List<Rectangle>();

	private readonly List<TeamCard> _teamCards = new List<TeamCard>();

	private readonly List<Button> _bestOfButtons = new List<Button>();

	private SchedulePanel? _schedulePanel;

	private MainWindowState _matchState;

	private bool _preMatchMasked;

	private bool _stateAnimating;

	private int _stateAnimationToken;

	private readonly TranslateTransform _preMatchTranslate = new TranslateTransform();

	private readonly TranslateTransform _inMatchTranslate = new TranslateTransform();

	private readonly TranslateTransform _previewTranslate = new TranslateTransform();

	internal static readonly TimeSpan StateTransitionDuration = TimeSpan.FromMilliseconds(220L);

	private bool _shuttingDown;

	private double _mixerFaderHeight = 34.0;

	private int _mixerFillPending;

	private readonly MasterMixerChannel _masterChannel = new MasterMixerChannel();

	private string _confirmPreMatchReason = string.Empty;

	internal const double BackStripWidth = 60.0;

	internal const double InMatchScheduleColumnWidth = 520.0;

	internal const double PreviewAspectRatio = 1.7777777777777777;

	internal const double StreamCardGutter = 12.0;

	private bool _applyingLiveControl;

	private int _liveSceneItems;

	private Guid[] _liveSceneIds = Array.Empty<Guid>();

	private bool _liveDrivenSuspendedForProbe;

	private string _halfStateText = "第1局上半场";

	internal Func<string, bool> ConfirmLootModeHandler { get; set; } = (string _) => true;

	internal int ConfirmLootModeCalls { get; private set; }

	internal string LastLootModePrompt { get; private set; } = string.Empty;

	internal bool IsLootModeForProbe => _lootMode;

	internal LootControlPanel? LootPanelForProbe => _lootPanel;

	internal double LootScheduleColumnWidthForProbe => ScheduleColumn.Width.Value;

	internal double LootBackStripColumnWidthForProbe => BackStripColumn.Width.Value;

	internal double LootRightColumnWidthForProbe => ScheduleRightColumn.Width.Value;

	internal bool LootInMatchPanelVisibleForProbe
	{
		get
		{
			Grid inMatchColumnHost = InMatchColumnHost;
			if (inMatchColumnHost != null && inMatchColumnHost.Visibility == Visibility.Visible)
			{
				Grid inMatchPanelHost = InMatchPanelHost;
				if (inMatchPanelHost == null)
				{
					return false;
				}
				return inMatchPanelHost.Visibility == Visibility.Visible;
			}
			return false;
		}
	}

	internal bool LootPanelVisibleForProbe
	{
		get
		{
			Grid lootPanelHost = LootPanelHost;
			if (lootPanelHost == null)
			{
				return false;
			}
			return lootPanelHost.Visibility == Visibility.Visible;
		}
	}

	internal bool LootBadgeVisibleForProbe
	{
		get
		{
			TextBlock lootModeBadge = LootModeBadge;
			if (lootModeBadge == null)
			{
				return false;
			}
			return lootModeBadge.Visibility == Visibility.Visible;
		}
	}

	internal FrameworkElement LootPanelHostForProbe => LootPanelHost;

	internal FrameworkElement LootModeBadgeForProbe => LootModeBadge;

	internal Border LootStartupToastForProbe => LootStartupToast;

	internal (bool Visible, string Text) LootStartupToastStateForProbe
	{
		get
		{
			Border lootStartupToast = LootStartupToast;
			return (Visible: lootStartupToast != null && lootStartupToast.Visibility == Visibility.Visible, Text: LootStartupToastText?.Text ?? string.Empty);
		}
	}

	internal Func<string, bool> ConfirmClearScheduleHandler { get; set; } = (string _) => true;

	internal int ConfirmClearScheduleCalls { get; private set; }

	internal string LastClearSchedulePrompt { get; private set; } = string.Empty;

	internal bool DarkTitleBarAppliedForProbe { get; private set; }

	internal bool DarkTitleBarAttemptedForProbe { get; private set; }

	internal string DarkTitleBarStatusForProbe { get; private set; } = "尚未尝试";

	public DirectorProject Project => _project;

	public string StatusMessage { get; private set; } = string.Empty;

	public string StreamButtonText
	{
		get
		{
			if (_streamSink == null)
			{
				return "开始推流";
			}
			return "停止推流";
		}
	}

	public string RecordButtonText
	{
		get
		{
			if (_recorder == null)
			{
				return "开始录制";
			}
			return "停止录制";
		}
	}

	public string MonitorButtonText
	{
		get
		{
			if (!_project.Audio.Monitor.IsRunning)
			{
				return "监听：关";
			}
			return "监听：开";
		}
	}

	public bool AutoSaveOnClose { get; set; } = true;

	public MainWindowState MatchState => _matchState;

	public bool AnimateStateTransitions { get; set; } = true;

	public bool CanConfirmPreMatch
	{
		get
		{
			DirectorProject project = _project;
			if (project == null)
			{
				return false;
			}
			return project.PreMatch?.IsRosterValid ?? false;
		}
	}

	internal bool StandalonePreviewOpenForProbe => _standalonePreview != null;

	internal bool MainPreviewVisibleForProbe => PreviewPane.Visibility == Visibility.Visible;

	internal bool StandalonePreviewHintVisibleForProbe => StandalonePreviewHint.Visibility == Visibility.Visible;

	internal (double Strip, double InfoLeft, double Middle, double InfoRight, double Total) BodyColumnWidths
	{
		get
		{
			ColumnDefinitionCollection columnDefinitions = BodyGrid.ColumnDefinitions;
			return (Strip: columnDefinitions[0].ActualWidth, InfoLeft: columnDefinitions[1].ActualWidth, Middle: columnDefinitions[2].ActualWidth, InfoRight: columnDefinitions[3].ActualWidth, Total: BodyGrid.ActualWidth);
		}
	}

	internal IReadOnlyList<string> TopBarRegions
	{
		get
		{
			Border border = RootGrid.Children.OfType<Border>().FirstOrDefault((Border b) => Grid.GetRow(b) == 0);
			if (border == null || !(border.Child is Grid grid))
			{
				return Array.Empty<string>();
			}
			return grid.Children.OfType<FrameworkElement>().OrderBy(Grid.GetColumn).Select((FrameworkElement element) =>
			{
				if (element is Button button)
				{
					if (button.Content is string result)
					{
						return result;
					}
				}
				else if (element is Border border2)
				{
					if (border2.Child is TextBlock textBlock)
					{
						return textBlock.Text;
					}
					return CurrentMatchText.Text;
				}
				return string.Empty;
			})
				.ToList();
		}
	}

	internal Border CurrentMatchBarForProbe => CurrentMatchBar;

	internal Border StreamInfoBarForProbe => StreamInfoBar;

	internal TextBlock PreviewInfoTextForProbe => PreviewInfoText;

	internal bool PreviewInfoOutsidePreviewPane
	{
		get
		{
			if (!VisualDescendants(PreviewPane).Contains(PreviewInfoText))
			{
				return VisualDescendants(StreamInfoBar).Contains(PreviewInfoText);
			}
			return false;
		}
	}

	internal string PreviewPaneTextForProbe => string.Join(" | ", from t in VisualDescendants(PreviewPane).OfType<TextBlock>()
		select t.Text);

	internal (Border Video, Border Audio) StreamCardsForProbe => (Video: VideoStreamCard, Audio: AudioStreamCard);

	internal FrameworkElement StreamCardsGridForProbe => StreamCardsGrid;

	internal IReadOnlyList<AudioSourceBase> MixerSourcesForProbe => (from strip in MixerList.Children.OfType<AudioMixerStrip>()
		select strip.SourceForProbe).OfType<AudioSourceBase>().ToList();

	internal int AudioSourceCountForProbe => _project.Sources.OfType<AudioSourceBase>().Count();

	internal double VideoStreamCardHeightForProbe => VideoStreamCard.ActualHeight;

	internal double AudioStreamCardHeightForProbe => AudioStreamCard.ActualHeight;

	internal double MixerFaderHeightForProbe => _mixerFaderHeight;

	internal AudioMixerStrip MasterStripForProbe => MasterStrip;

	internal ScrollViewer MixerScrollForProbe => MixerScroll;

	internal StackPanel MixerListForProbe => MixerList;

	internal MasterMixerChannel MasterChannelForProbe => _masterChannel;

	internal double VideoListViewportHeightForProbe
	{
		get
		{
			DependencyObject parent = VisualTreeHelper.GetParent(VideoSourceList);
			while (parent != null && !(parent is ScrollViewer))
			{
				parent = VisualTreeHelper.GetParent(parent);
			}
			if (!(parent is ScrollViewer scrollViewer))
			{
				return 0.0;
			}
			return scrollViewer.ViewportHeight;
		}
	}

	internal (bool Visible, double Width) BackStripForProbe => (Visible: BackStrip.Visibility == Visibility.Visible, Width: BackStripColumn.ActualWidth);

	internal int RootGridChildCountForProbe => RootGrid.Children.Count;

	internal int BodyChildCountForProbe => BodyGrid.Children.OfType<FrameworkElement>().Count((FrameworkElement child) => child != LootStartupToast);

	internal double BodyHeightForProbe => BodyGrid.ActualHeight;

	internal int PreviewColumnChildCountForProbe => PreviewColumn.Children.Count;

	internal IReadOnlyList<string> ButtonTextsForProbe => (from b in VisualDescendants(RootGrid).OfType<Button>()
		select (b.Content as string) ?? string.Empty).ToList();

	internal IReadOnlyList<string> VisibleTextsForProbe => (from t in VisualDescendants(RootGrid).OfType<TextBlock>()
		select t.Text).ToList();

	internal Button ConsoleButtonForProbe => ConsoleButton;

	internal bool KeepsSystemTitleBarForProbe => WindowStyle == WindowStyle.SingleBorderWindow;

	internal Button StreamButtonForProbe => StreamButton;

	internal Border PreMatchPanelForProbe => PreMatchPanelHost;

	internal Grid InMatchPanelForProbe => InMatchPanelHost;

	internal Border BackStripElementForProbe => BackStrip;

	internal SchedulePanel? SchedulePanelForProbe => _schedulePanel;

	internal OutputHub? OutputHubForProbe => _outputHub;

	internal Grid InMatchColumnHostForProbe => InMatchColumnHost;

	internal bool OverlayFadeTimerActiveForProbe => _overlayFadeTimer != null;

	internal Button PreMatchConfirmButtonForProbe => ConfirmPreMatchButton;

	internal UniformGrid BestOfPanelForProbe => BestOfPanel;

	internal StackPanel ScheduleFrozenHostForProbe => ScheduleFrozenHost;

	internal (int BestOfRow, int TeamsRow, IReadOnlyList<int> TeamColumns) PreMatchRowsForProbe
	{
		get
		{
			List<int> item = PreMatchTeamsPanel.Children.OfType<TeamCard>().Select(Grid.GetColumn).ToList();
			return (BestOfRow: Grid.GetRow(BestOfPanel), TeamsRow: Grid.GetRow(PreMatchTeamsPanel), TeamColumns: item);
		}
	}

	internal UniformGrid MapPickTeamPanelForProbe { get; } = new UniformGrid();

	internal IReadOnlyList<Button> MapPickTeamButtonsForProbe => Array.Empty<Button>();

	internal int MapPickTeamCheckedIndexForProbe => -1;

	internal string CurrentMatchTrimming => CurrentMatchText.TextTrimming.ToString();

	internal string CurrentMatchTextForProbe => CurrentMatchText.Text;

	internal string CurrentStateTextForProbe => CurrentStateText.Text;

	internal string CurrentProgressTextForProbe => CurrentProgressText.Text;

	internal string HalfStateTextForProbe => _halfStateText;

	internal string ScheduleProgressTextForProbe => _schedulePanel?.ProgressTextForProbe ?? string.Empty;

	internal string CurrentScheduleCardTitle => _schedulePanel?.CurrentCardTitle ?? string.Empty;

	internal int CurrentScheduleCardIndex
	{
		get
		{
			SchedulePanel schedulePanel = _schedulePanel;
			if (schedulePanel != null)
			{
				IReadOnlyList<ScheduleCard> cards = schedulePanel.Cards;
				if (cards != null && cards.Count > 0)
				{
					return schedulePanel.CurrentCardIndex;
				}
			}
			return -1;
		}
	}

	internal (int BoNumber, MatchHalf Half) SelectedScheduleHalf => _schedulePanel?.Selected ?? (1, MatchHalf.Upper);

	internal bool PreMatchPanelVisibleForProbe => PreMatchPanelHost.Visibility == Visibility.Visible;

	internal bool InMatchPanelVisibleForProbe => InMatchColumnHost.Visibility == Visibility.Visible;

	internal bool PreMatchMaskVisibleForProbe => PreMatchMask.Visibility == Visibility.Visible;

	internal bool SchedulePanelVisibleForProbe
	{
		get
		{
			if (InMatchColumnHost.Visibility == Visibility.Visible)
			{
				SchedulePanel schedulePanel = _schedulePanel;
				if (schedulePanel != null)
				{
					IReadOnlyList<ScheduleCard> cards = schedulePanel.Cards;
					if (cards != null)
					{
						return cards.Count > 0;
					}
				}
				return false;
			}
			return false;
		}
	}

	internal bool ConfirmPreMatchEnabledForProbe => ConfirmPreMatchButton.IsEnabled;

	internal string ConfirmPreMatchReasonForProbe => _confirmPreMatchReason;

	internal bool StateTransitionInProgressForProbe => _stateAnimating;

	internal double PreMatchOpacityForProbe => PreMatchPanelHost.Opacity;

	internal double InMatchOpacityForProbe => InMatchPanelHost.Opacity;

	internal Border PreviewPaneForProbe => PreviewPane;

	internal Grid PreviewColumnForProbe => PreviewColumn;

	internal FrameworkElement PreviewStageForProbe => PreviewStage;

	internal PreviewVideoSink? PreviewSinkForProbe => _previewSink;

	internal bool OverlayPreviewHiddenForProbe => false;

	internal OverlaySnapshot? OverlaySnapshotForProbe => _overlaySnapshot;

	internal OverlayRenderer? OverlayRendererForProbe => _overlayRenderer;

	internal OverlayRenderFrame? OverlayFrameForProbe => _outputHub?.OverlayFrame;

	internal int OverlayRenderCountForProbe => _overlayRenderer?.RenderCount ?? 0;

	internal LiveControlState Live => _project.LiveControl;

	internal FlowStateRail FlowRailForProbe => FlowRail;

	internal int LiveSceneItemCountForProbe => _liveSceneItems;

	internal IReadOnlyList<Guid> LiveSceneSourceIdsForProbe => _liveSceneIds;

	internal int HalfSettledCountForProbe { get; private set; }

	internal bool IsLiveFadingForProbe => _overlayRenderer?.IsLiveFading ?? false;

	internal double OpeningSyntheticFadeForProbe => _project.Overlay.LiveSyntheticFade;

	internal bool OpeningFadeCompletedForProbe => _openingFadeCompleted;

	internal LiveSegment LiveSegmentForProbe => Live.Segment;

	internal IReadOnlyList<string> LiveJumpTargetsForProbe => Live.JumpTargets.Select((LiveJumpTarget target) => target.Label).ToList();

	internal FrameworkElement OverlayPhaseMenuForProbe => OverlayPhaseMenu;

	internal IReadOnlyList<string> OverlayPhaseMenuLabelsForProbe => (from button in OverlayPhaseMenuItems.Children.OfType<Button>()
		select (button.Content as string) ?? string.Empty).ToList();

	internal string OverlayPhaseStatusTextForProbe => OverlayPhaseStatusText.Text;

	internal OverlayPhase EffectiveOverlayPhaseForProbe => _overlayRenderer?.EffectivePhase ?? _overlaySnapshot?.Current.Phase ?? OverlayPhase.Idle;

	internal OverlayPhase AutomaticOverlayPhaseForProbe => _overlaySnapshot?.Current.Phase ?? OverlayPhase.Idle;

	internal IReadOnlyList<OverlayLayerKind> OverlayVisibleKindsForProbe
	{
		get
		{
			IReadOnlyList<OverlayLayerKind> readOnlyList = _outputHub?.OverlayFrame.VisibleItems.Select((OverlayDrawItem item) => item.Kind).ToList();
			return readOnlyList ?? Array.Empty<OverlayLayerKind>();
		}
	}

	internal (bool Found, int Width, int Height, int Opaque, int Dark, int Light, bool CornerOpaque) LiveSyntheticPixelsForProbe
	{
		get
		{
			OverlayDrawItem overlayDrawItem = _outputHub?.OverlayFrame.VisibleItems.FirstOrDefault((OverlayDrawItem candidate) => candidate.Id == "openingPanel");
			if ((object)overlayDrawItem == null)
			{
				return (Found: false, Width: 0, Height: 0, Opaque: 0, Dark: 0, Light: 0, CornerOpaque: false);
			}
			OverlayBitmap bitmap = overlayDrawItem.Bitmap;
			int num = 0;
			int num2 = 0;
			int num3 = 0;
			for (int num4 = 0; num4 < bitmap.Height; num4++)
			{
				for (int num5 = 0; num5 < bitmap.Width; num5++)
				{
					int num6 = (num4 * bitmap.Width + num5) * 4;
					if (bitmap.Pixels[num6 + 3] >= 200)
					{
						num++;
						int num7 = (bitmap.Pixels[num6 + 2] * 30 + bitmap.Pixels[num6 + 1] * 59 + bitmap.Pixels[num6] * 11) / 100;
						if (num7 < 60)
						{
							num2++;
						}
						else if (num7 > 150)
						{
							num3++;
						}
					}
				}
			}
			bool item = bitmap.Width > 0 && bitmap.Pixels[3] >= 200;
			return (Found: true, Width: bitmap.Width, Height: bitmap.Height, Opaque: num, Dark: num2, Light: num3, CornerOpaque: item);
		}
	}

	internal OverlayPhaseTransition? OverlayTransitionForProbe => _overlayRenderer?.Transition;

	internal IReadOnlyList<string> OverlayControlButtonTextsForProbe
	{
		get
		{
			List<string> list = new List<string>();
			CollectButtonTexts(OverlayControlPanel, list);
			return list;
		}
	}

	internal FrameworkElement OverlayControlPanelForProbe => OverlayControlPanel;

	internal SceneItem? SelectedSceneItemForProbe => _selectedItem;

	internal bool PreviewSelectionBoxVisibleForProbe
	{
		get
		{
			Rectangle selectionBox = _selectionBox;
			if (selectionBox == null)
			{
				return false;
			}
			return selectionBox.Visibility == Visibility.Visible;
		}
	}

	internal int PreviewHandleCountForProbe => Enumerable.Count(_selectionHandles, (Rectangle h) => h.Visibility == Visibility.Visible);

	internal Rect PreviewSelectionRectForProbe
	{
		get
		{
			if (_selectionBox != null)
			{
				return new Rect(Canvas.GetLeft(_selectionBox), Canvas.GetTop(_selectionBox), _selectionBox.Width, _selectionBox.Height);
			}
			return Rect.Empty;
		}
	}

	internal int PreviewCompositePixelWidthForProbe => _previewBitmap?.PixelWidth ?? 0;

	internal long PreviewCopiesForProbe => _previewSink?.Copies ?? 0;

	internal int PreviewColumnIndexForProbe => Grid.GetColumn(PreviewColumn);

	internal int PreMatchPanelColumnIndexForProbe => Grid.GetColumn(PreMatchPanelHost);

	internal int InMatchPanelColumnIndexForProbe => Grid.GetColumn(InMatchColumnHost);

	internal double PreviewTranslateXForProbe => _previewTranslate.X;

	internal IReadOnlyList<ScheduleSlotPicker>? OnFieldSurvivorPickersForProbe => _schedulePanel?.OnFieldSurvivorPickersForProbe;

	internal ScheduleSlotPicker? OnFieldHunterPickerForProbe => _schedulePanel?.OnFieldHunterPickerForProbe;

	internal bool OnFieldNoteRemovedForProbe => true;

	internal AssignmentCard? AssignmentCardForProbe
	{
		get
		{
			SchedulePanel schedulePanel = _schedulePanel;
			if (schedulePanel == null)
			{
				return null;
			}
			return schedulePanel.Cards.OfType<AssignmentCard>().FirstOrDefault();
		}
	}

	internal SettlementCard? SettlementCardForProbe
	{
		get
		{
			SchedulePanel schedulePanel = _schedulePanel;
			if (schedulePanel == null)
			{
				return null;
			}
			return schedulePanel.Cards.OfType<SettlementCard>().FirstOrDefault();
		}
	}

	internal TimeSpan StateTransitionDurationForProbe => StateTransitionDuration;

	internal Button BackToPreMatchButtonForProbe => BackToPreMatchButton;

	internal Button ConfirmPreMatchButtonForProbe => ConfirmPreMatchButton;

	internal Button ReEditButtonForProbe => ReEditButton;

	internal string ReEditButtonTextForProbe => (ReEditButton.Content as string) ?? string.Empty;

	internal double ScheduleScrollOffsetForProbe => ScheduleScroll.VerticalOffset;

	public int TargetFps => _project.TargetFps;

	public int RecordFps => _project.RecordFps;

	public int StreamFps => _project.StreamFps;

	public int RecordHeight => _project.RecordHeight;

	public int StreamHeight => _project.StreamHeight;

	public int RecordWidth => OutputRate.WidthForHeight(_project.RecordHeight);

	public int StreamWidth => OutputRate.WidthForHeight(_project.StreamHeight);

	public string OutputSettingsSummary => "录制 " + OutputRate.DescribeOutput(_project.RecordFps, _project.RecordHeight) + " ｜ 推流 " + OutputRate.DescribeOutput(_project.StreamFps, _project.StreamHeight) + "（" + _project.StreamBitrateKbps + " kbps）";

	public FfmpegStreamSink? StreamSink => _streamSink;

	public Mp4RecorderSink? Recorder => _recorder;

	internal bool RecorderAutoStartedForProbe => _recorderAutoStarted;

	internal Func<DirectorSource, IReadOnlyList<ApplicationAudioSource>, bool>? SourceRemovalConfirmationForProbe { get; set; }

	internal string LastSourceRemovalPromptForProbe { get; private set; } = string.Empty;

	public event Action? ProjectAttached;

	public event Action<string>? StatusChanged;

	public event PropertyChangedEventHandler? PropertyChanged;

	private void InitLootMode()
	{
		LootPanelHost.Children.Clear();
		_lootPanel = new LootControlPanel(this);
		_lootPanel.StateChanged += ApplyLootState;
		LootPanelHost.Children.Add(_lootPanel.Root);
		if (!_lootToastHooked)
		{
			_lootToastHooked = true;
			ProjectAttached += () =>
			{
				ShowLootStartupToastIfNeeded();
			};
		}
		ShowLootStartupToastIfNeeded();
	}

	private void ShowLootStartupToastIfNeeded()
	{
		if (_lootMode || LootStartupToast == null)
		{
			return;
		}
		DirectorProject project = _project;
		if (project == null || !project.LootModeUsedLastSession)
		{
			HideLootStartupToast(animate: false);
			return;
		}
		LootStartupToastText.Text = "上次进入摸金模式时已清空普通赛程数据";
		_project.LootModeUsedLastSession = false;
		LootStartupToast.BeginAnimation(UIElement.OpacityProperty, null);
		LootStartupToast.Opacity = 0.0;
		LootStartupToast.Visibility = Visibility.Visible;
		LootStartupToast.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160L)));
		_lootToastTimer?.Stop();
		_lootToastTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(4L)
		};
		_lootToastTimer.Tick += (object? _, EventArgs _) =>
		{
			_lootToastTimer?.Stop();
			HideLootStartupToast(animate: true);
		};
		_lootToastTimer.Start();
	}

	private void HideLootStartupToast(bool animate)
	{
		_lootToastTimer?.Stop();
		if (LootStartupToast == null)
		{
			return;
		}
		if (!animate)
		{
			LootStartupToast.BeginAnimation(UIElement.OpacityProperty, null);
			LootStartupToast.Opacity = 0.0;
			LootStartupToast.Visibility = Visibility.Collapsed;
			return;
		}
		DoubleAnimation doubleAnimation = new DoubleAnimation(LootStartupToast.Opacity, 0.0, TimeSpan.FromMilliseconds(220L));
		doubleAnimation.Completed += (object? _, EventArgs _) =>
		{
			LootStartupToast.Visibility = Visibility.Collapsed;
			LootStartupToast.Opacity = 0.0;
		};
		LootStartupToast.BeginAnimation(UIElement.OpacityProperty, doubleAnimation);
	}

	private void OnLootToastClick(object sender, MouseButtonEventArgs e)
	{
		HideLootStartupToast(animate: true);
	}

	internal bool RequestSwitchToLootMode()
	{
		if (_lootMode)
		{
			return false;
		}
		string text = "进入摸金模式会立即清空当前普通模式的赛程与赛前信息（不可恢复），并隐藏相关界面。确定进入摸金模式吗？";
		ConfirmLootModeCalls++;
		LastLootModePrompt = text;
		if (!ConfirmLootModeHandler(text))
		{
			SetStatus("已取消：保持普通模式。");
			return false;
		}
		EnterLootMode();
		return true;
	}

	internal bool RequestSwitchToNormalMode()
	{
		if (!_lootMode)
		{
			return false;
		}
		string text = "退出摸金模式会清空摸金模式填写的当前上场/赛道与倒计时（新控件位置保留），并恢复普通模式界面。确定退出吗？";
		ConfirmLootModeCalls++;
		LastLootModePrompt = text;
		if (!ConfirmLootModeHandler(text))
		{
			SetStatus("已取消：保持摸金模式。");
			return false;
		}
		ExitLootMode();
		return true;
	}

	private void EnterLootMode()
	{
		if (!_lootMode)
		{
			_project.Schedule.Clear();
			_project.PreMatch.ResetToEmpty();
			_project.LootModeUsedLastSession = true;
			_project.OpeningCountdownSeconds = 300;
			_project.Overlay.EnsureCurrentPlayerLayer();
			_project.Overlay.EnsureLootScoreLayer();
			_project.Overlay.LootMode = true;
			_project.LiveControl.LootMode = true;
			_project.LiveControl.Segment = LiveSegment.Opening;
			_project.LiveControl.StepIndex = 0;
			_lootMode = true;
			_matchState = MainWindowState.InMatch;
			_preMatchMasked = false;
			ReloadSchedulePanel();
			RebuildPreMatchPanel();
			ApplyMatchStateVisuals();
			UpdateLootModeUi();
			_lootPanel?.ShowState(FlowStepKind.PreMatch);
			_lootPanel?.SyncFromModel();
			ApplyLiveControl("流与控件控制：摸金模式 · 赛前");
			RefreshOverlayForProbe();
			RefreshLiveScene();
			HideLootStartupToast(animate: false);
			SetStatus("已进入摸金模式：普通赛程与赛前信息已清空（不可恢复）。右栏填写当前上场 / 赛道 / 倒计时。");
		}
	}

	private void ExitLootMode()
	{
		if (_lootMode)
		{
			_project.Schedule.LootPlayerName = string.Empty;
			_project.Schedule.LootPlayerPlatform = LootPlayerPlatform.Phone;
			_project.Schedule.LootScore = null;
			_project.OpeningCountdownSeconds = 300;
			_project.Overlay.LootMode = false;
			_project.LiveControl.LootMode = false;
			_project.LiveControl.Segment = LiveSegment.Opening;
			_project.LiveControl.StepIndex = 0;
			_lootMode = false;
			_matchState = MainWindowState.PreMatch;
			_preMatchMasked = false;
			ReloadSchedulePanel();
			RebuildPreMatchPanel();
			ApplyMatchStateVisuals();
			UpdateLootModeUi();
			_lootPanel?.SyncFromModel();
			ApplyLiveControl("流与控件控制：普通模式 · 开场");
			RefreshOverlayForProbe();
			RefreshLiveScene();
			SetStatus("已退出摸金模式：摸金内容已清空，回到普通模式（赛程与赛前信息保持已清空状态）。");
		}
	}

	private void UpdateLootModeUi()
	{
		bool lootMode = _lootMode;
		if (LootModeBadge != null)
		{
			LootModeBadge.Visibility = ((!lootMode) ? Visibility.Collapsed : Visibility.Visible);
		}
		if (LootPanelHost != null)
		{
			LootPanelHost.Visibility = ((!lootMode) ? Visibility.Collapsed : Visibility.Visible);
		}
		NewFlowControl?.SetLootModeVisual(lootMode);
		if (InMatchPanelHost != null)
		{
			InMatchPanelHost.Visibility = (lootMode ? Visibility.Collapsed : Visibility.Visible);
		}
		RowDefinitionCollection rowDefinitionCollection = InMatchColumnHost?.RowDefinitions;
		if (rowDefinitionCollection != null && rowDefinitionCollection.Count >= 3)
		{
			rowDefinitionCollection[0].Height = (lootMode ? new GridLength(0.0) : new GridLength(1.0, GridUnitType.Star));
			rowDefinitionCollection[1].Height = (lootMode ? new GridLength(1.0, GridUnitType.Star) : GridLength.Auto);
		}
		if (lootMode)
		{
			CurrentMatchText.Text = string.Empty;
			HideLootStartupToast(animate: false);
		}
		else
		{
			RefreshMatchupText();
		}
	}

	private void ApplyLootState(FlowStepKind state)
	{
		LiveControlState live = _project.LiveControl;
		_project.Overlay.EnsureLootScoreLayer();
		live.Segment = state switch
		{
			FlowStepKind.Gameplay => LiveSegment.InGame,
			FlowStepKind.PostGame => LiveSegment.PostGame,
			_ => LiveSegment.Opening,
		};
		live.StepIndex = 0;
		ApplyLiveControl("流与控件控制：摸金模式 · " + state switch
		{
			FlowStepKind.Gameplay => "游戏画面",
			FlowStepKind.PostGame => "赛后数据",
			_ => "赛前准备",
		});
		RefreshOverlayForProbe();
		RefreshLiveScene();
	}

	private void ApplyLootModeVisuals()
	{
		if (!_lootMode)
		{
			UpdateLootModeUi();
			return;
		}
		PreMatchPanelHost.Visibility = Visibility.Collapsed;
		InMatchColumnHost.Visibility = Visibility.Visible;
		PreMatchMask.Visibility = Visibility.Collapsed;
		BackStrip.Visibility = Visibility.Collapsed;
		UpdateLootModeUi();
	}

	private void ApplyLootModeColumns()
	{
		if (_lootMode)
		{
			Grid.SetColumn(InMatchColumnHost, 3);
			Grid.SetColumn(PreviewColumn, 1);
			Grid.SetColumnSpan(PreviewColumn, 2);
			Grid.SetColumn(ScheduleColumnOwnerPreMatchPanelHost(), 1);
			ScheduleColumn.Width = new GridLength(0.0);
			BackStripColumn.Width = new GridLength(0.0);
			ScheduleRightColumn.Width = new GridLength(520.0);
			BackStrip.Visibility = Visibility.Collapsed;
		}
	}

	private FrameworkElement ScheduleColumnOwnerPreMatchPanelHost()
	{
		return PreMatchPanelHost;
	}

	internal void EnterLootModeForProbe()
	{
		if (!_lootMode)
		{
			_lootMode = false;
			EnterLootMode();
		}
	}

	internal void ExitLootModeForProbe()
	{
		if (_lootMode)
		{
			ExitLootMode();
		}
	}

	internal void CloseLootStartupToastForProbe()
	{
		HideLootStartupToast(animate: false);
	}

	internal void SetLootModeUsedMarkerForProbe(bool used)
	{
		_project.LootModeUsedLastSession = used;
		ShowLootStartupToastIfNeeded();
	}

	internal IReadOnlyList<OverlayLayerKind> LootVisibleOverlayKindsForProbe()
	{
		return _overlayRenderer?.Render().Items.Select((OverlayDrawItem item) => item.Kind).ToList() ?? new List<OverlayLayerKind>();
	}

	public MainWindow()
	{
		InitializeComponent();
		SourceInitialized += OnSourceInitializedForTheme;
		MasterStrip.DataContext = _masterChannel;
		MasterStrip.FaderHeight = _mixerFaderHeight;
		PreMatchPanelHost.RenderTransform = _preMatchTranslate;
		InMatchPanelHost.RenderTransform = _inMatchTranslate;
		PreviewColumn.RenderTransform = _previewTranslate;
		PreviewStage.SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			UpdatePreviewAspect();
		};
		PreviewPane.SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			if (_selectionBox != null)
			{
				UpdatePreviewOverlay();
			}
		};
		AudioStreamCard.SizeChanged += OnAudioStreamCardSizeChanged;
		ConfirmClearScheduleHandler = (string message) => MessageBox.Show(this, message, "撤回赛程信息", MessageBoxButton.YesNo, MessageBoxImage.Exclamation) == MessageBoxResult.Yes;
		ConfirmLootModeHandler = (string message) => MessageBox.Show(this, message, "切换模式", MessageBoxButton.YesNo, MessageBoxImage.Exclamation) == MessageBoxResult.Yes;
		ApplyMatchStateVisuals();
		WireNewFlowControl();
		ScheduleHeaderRow.Visibility = Visibility.Collapsed;
		if (!App.AutomationMode || Environment.GetEnvironmentVariable("AID_FLOW_PRODUCT") == "1")
		{
			ScheduleFlowHeaderRow.Visibility = Visibility.Collapsed;
			Dispatcher.BeginInvoke((Action)(() =>
			{
					ScheduleFlowHeaderRow.Visibility = Visibility.Collapsed;
				ScheduleFrozenHost.Visibility = Visibility.Collapsed;
			}), DispatcherPriority.Loaded);
		}
		if (App.NewFlowMode)
		{
			EnableNewFlowLayout();
		}
		if (!App.AutomationMode || Environment.GetEnvironmentVariable("AID_FLOW_PRODUCT") == "1")
		{
			ScheduleFrozenHost.Visibility = Visibility.Collapsed;
		}
		WindowPlacement.ClampToWorkArea(this);
		_meterTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33L), DispatcherPriority.Render, OnMeterTick, Dispatcher);
		string defaultProjectPath = AppPaths.DefaultProjectPath;
		if (File.Exists(defaultProjectPath))
		{
			try
			{
				DirectorProject directorProject = DirectorProject.Load(defaultProjectPath);
				if (!App.AutomationMode && directorProject.Schedule.Halves.Count > 0)
				{
					try
					{
						Directory.CreateDirectory(AppPaths.ArtifactsDirectory);
						string text = System.IO.Path.Combine(AppPaths.ArtifactsDirectory, $"project-before-blank-schedule-{DateTime.Now:yyyyMMdd-HHmmss}.json");
						File.Copy(defaultProjectPath, text, overwrite: false);
						_blankScheduleBackupPath = text;
					}
					catch
					{
					}
					directorProject.Schedule.Clear();
					directorProject.Schedule.GetOrCreate(1, MatchHalf.Upper);
					_blankScheduleOnStartupApplied = true;
				}
				AttachProject(directorProject);
				SetStatus(_blankScheduleOnStartupApplied ? ("已按设置清空上次赛程录入（赛前队伍信息保留）· 进入赛程后重新填写" + ((_blankScheduleBackupPath.Length > 0) ? (" · 旧工程已备份到 " + _blankScheduleBackupPath) : string.Empty)) : ("已载入工程：" + defaultProjectPath));
			}
			catch (Exception ex)
			{
				AttachProject(new DirectorProject());
				SetStatus("载入工程失败（" + ex.Message + "），已新建空工程");
			}
		}
		else
		{
			AttachProject(new DirectorProject());
			SetStatus("新建空工程。点预览下方「视频流」面板的 ＋ 添加窗口捕捉。");
		}
		DataMigration.Result result = (Application.Current as App)?.StartupMigration;
		if ((object)result != null && result.Migrated)
		{
			SetStatus(result.Message);
		}
		if (!AppPaths.UsesAppData)
		{
			string statusMessage = StatusMessage;
			SetStatus(string.IsNullOrEmpty(statusMessage) ? AppPaths.DataDirectorySummary : (AppPaths.DataDirectorySummary + "\u3000·\u3000" + statusMessage));
		}
		if (_schedulePanel == null)
		{
			ReloadSchedulePanel();
		}
		// 正常启动如果上次已处于赛程内，直接回到赛程视图；否则 InMatchColumnHost
		// 一直保持 pre-match 的 Collapsed，右栏中央会没有承载面。
		if (!App.AutomationMode && _project?.LiveControl.Segment != LiveSegment.Opening)
		{
			SwitchMatchState(MainWindowState.InMatch, animate: false);
		}
		_meterTimer.Start();
		UpdatePreviewInfo();
		CheckProcessIntegrity();
		InitLootMode();
	}

	private void OnSourceInitializedForTheme(object? sender, EventArgs e)
	{
		DarkTitleBarAttemptedForProbe = true;
		nint handle = new WindowInteropHelper(this).Handle;
		if (handle == IntPtr.Zero)
		{
			DarkTitleBarStatusForProbe = "HWND 为空，无法设置 DWM 深色标题栏";
			return;
		}
		int pvAttribute = 1;
		int num = 20;
		int num2 = NativeMethods.DwmSetWindowAttribute(handle, num, ref pvAttribute, 4);
		if (num2 != 0)
		{
			num = 19;
			num2 = NativeMethods.DwmSetWindowAttribute(handle, num, ref pvAttribute, 4);
		}
		if (num2 != 0)
		{
			DarkTitleBarAppliedForProbe = false;
			DarkTitleBarStatusForProbe = $"DWM 深色标题栏不可用（HRESULT=0x{num2:X8}），保留原生标题栏";
			return;
		}
		int pvAttribute2 = -1;
		int num3 = NativeMethods.DwmGetWindowAttribute(handle, num, out pvAttribute2, 4);
		DarkTitleBarAppliedForProbe = num3 != 0 || pvAttribute2 != 0;
		DarkTitleBarStatusForProbe = ((num3 == 0) ? $"DWM 深色标题栏已设置（属性 {num}，读回 {pvAttribute2}）" : $"DWM 深色标题栏已设置（属性 {num}，读回失败 HRESULT=0x{num3:X8}）");
	}

	private void UpdatePreMatchConfirmState()
	{
		if (ConfirmPreMatchButton == null || _project?.PreMatch == null)
		{
			return;
		}
		List<string> list = _project.PreMatch.ValidateRoster();
		bool flag = list.Count == 0;
		ConfirmPreMatchButton.IsEnabled = flag;
		if (flag)
		{
			ConfirmPreMatchButton.ClearValue(Control.BackgroundProperty);
			ConfirmPreMatchButton.ClearValue(Control.BorderBrushProperty);
			ConfirmPreMatchButton.ClearValue(Control.ForegroundProperty);
			_confirmPreMatchReason = string.Empty;
			return;
		}
		ConfirmPreMatchButton.Background = ThemeResource<Brush>("EdPanelAlt") ?? Brushes.DimGray;
		ConfirmPreMatchButton.BorderBrush = ThemeResource<Brush>("EdBorder") ?? Brushes.Gray;
		ConfirmPreMatchButton.Foreground = ThemeResource<Brush>("EdTextDim") ?? Brushes.Gray;
		string text = string.Join("；", list.Take(4));
		if (list.Count > 4)
		{
			text += $"；…共 {list.Count} 项";
		}
		string text2 = "还不能确认：" + text;
		if (text2 != _confirmPreMatchReason)
		{
			_confirmPreMatchReason = text2;
			SetStatus(text2);
		}
	}

	private void OnConfirmPreMatchClick(object sender, RoutedEventArgs e)
	{
		ConfirmPreMatch();
	}

	internal bool ConfirmPreMatch(bool animate = true)
	{
		List<string> list = _project.PreMatch.ValidateRoster();
		if (list.Count > 0)
		{
			string text = string.Join("；", list.Take(4));
			if (list.Count > 4)
			{
				text += $"；…共 {list.Count} 项";
			}
			SetStatus("赛前信息还没填完，不能进入赛程：" + text);
			UpdatePreMatchConfirmState();
			return false;
		}
		ReloadSchedulePanel();
		_preMatchMasked = false;
		SwitchMatchState(MainWindowState.InMatch, animate && AnimateStateTransitions);
		List<string> list2 = _schedulePanel?.CurrentRecord?.ValidateOnField(_project.PreMatch) ?? new List<string>();
		string text2 = ((list2.Count == 0) ? string.Empty : (" " + string.Join("；", list2.Take(2))));
		SetStatus("赛前信息已确认 → 进入赛程（" + _project.PreMatch.BestOfText + "）。" + text2);
		return true;
	}

	private void OnBackToPreMatchClick(object sender, RoutedEventArgs e)
	{
		ConfirmClearScheduleCalls++;
		LastClearSchedulePrompt = "撤回赛程信息内的全部录入（所有 BO / 半场都会清空）并返回赛前信息？";
		if (!ConfirmClearScheduleHandler("撤回赛程信息内的全部录入（所有 BO / 半场都会清空）并返回赛前信息？"))
		{
			SetStatus("已取消：赛程信息保持原样。");
		}
		else
		{
			BackToPreMatch();
		}
	}

	internal bool BackToPreMatch(bool animate = true)
	{
		_project.Schedule.Clear();
		_schedulePanel?.ResetForWithdraw();
		ResetMatchProgressText();
		_preMatchMasked = true;
		SwitchMatchState(MainWindowState.PreMatch, animate && AnimateStateTransitions);
		SetStatus("已撤回赛程信息：所有 BO / 半场已清空。赛前信息已锁定，点「重新编辑」继续修改。");
		return true;
	}

	private void ResetMatchProgressText()
	{
		_halfStateText = "第1局上半场";
		CurrentStateText.Text = "当前填写 第1局上半场";
		CurrentProgressText.Text = string.Empty;
		RefreshMatchupText();
	}

	private void OnReEditClick(object sender, RoutedEventArgs e)
	{
		_preMatchMasked = false;
		UpdateMaskVisibility();
		UpdatePreMatchConfirmState();
		SetStatus("赛前信息已解锁，可以继续编辑。");
	}

	private void SwitchMatchState(MainWindowState target, bool animate)
	{
		if (_matchState == target)
		{
			ApplyMatchStateVisuals();
			return;
		}
		_matchState = target;
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("MatchState"));
		if (!animate)
		{
			ApplyMatchStateVisuals();
		}
		else
		{
			AnimateMatchState(target);
		}
	}

	private void ApplyMatchStateVisuals()
	{
		_stateAnimationToken++;
		_stateAnimating = false;
		PreMatchPanelHost.BeginAnimation(UIElement.OpacityProperty, null);
		InMatchColumnHost.BeginAnimation(UIElement.OpacityProperty, null);
		_preMatchTranslate.BeginAnimation(TranslateTransform.XProperty, null);
		_inMatchTranslate.BeginAnimation(TranslateTransform.XProperty, null);
		PreviewColumn.BeginAnimation(UIElement.OpacityProperty, null);
		_previewTranslate.BeginAnimation(TranslateTransform.XProperty, null);
		ApplyMatchColumns();
		bool flag = _matchState == MainWindowState.PreMatch;
		PreMatchPanelHost.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
		InMatchColumnHost.Visibility = (flag ? Visibility.Collapsed : Visibility.Visible);
		PreMatchPanelHost.Opacity = 1.0;
		InMatchColumnHost.Opacity = 1.0;
		_preMatchTranslate.X = 0.0;
		_inMatchTranslate.X = 0.0;
		PreviewColumn.Opacity = 1.0;
		_previewTranslate.X = 0.0;
		PreMatchPanelHost.IsHitTestVisible = flag;
		InMatchColumnHost.IsHitTestVisible = !flag;
		UpdateMaskVisibility();
		UpdatePreMatchConfirmState();
		ApplyLootModeVisuals();
	}

	private void ApplyMatchColumns()
	{
		if (_newFlowLayout)
		{
			Grid.SetColumn(PreviewColumn, 1);
			Grid.SetColumnSpan(PreviewColumn, 2);
			return;
		}
		bool flag = _matchState == MainWindowState.PreMatch;
		Grid.SetColumn(PreMatchPanelHost, 1);
		Grid.SetColumn(PreMatchMask, 1);
		Grid.SetColumn(InMatchColumnHost, 3);
		Grid.SetColumn(PreviewColumn, (!flag) ? 1 : 2);
		Grid.SetColumnSpan(PreviewColumn, 2);
		PreviewColumn.HorizontalAlignment = HorizontalAlignment.Stretch;
		ScheduleColumn.Width = new GridLength(flag ? 447 : 0);
		ScheduleRightColumn.Width = new GridLength(flag ? 0.0 : 520.0);
		BackStripColumn.Width = new GridLength(flag ? 0.0 : 60.0);
		BackStrip.Visibility = (flag ? Visibility.Collapsed : Visibility.Visible);
		ApplyLootModeColumns();
	}

	private double PreviewOffsetX()
	{
		try
		{
			return PreviewColumn.TranslatePoint(new Point(0.0, 0.0), BodyGrid).X;
		}
		catch
		{
			return 0.0;
		}
	}

	private void AnimateMatchState(MainWindowState target)
	{
		FrameworkElement show = ((target == MainWindowState.InMatch) ? ((FrameworkElement)InMatchColumnHost) : ((FrameworkElement)PreMatchPanelHost));
		FrameworkElement hide = ((target == MainWindowState.InMatch) ? ((FrameworkElement)PreMatchPanelHost) : ((FrameworkElement)InMatchColumnHost));
		TranslateTransform showTranslate = ((target == MainWindowState.InMatch) ? _inMatchTranslate : _preMatchTranslate);
		TranslateTransform hideTranslate = ((target == MainWindowState.InMatch) ? _preMatchTranslate : _inMatchTranslate);
		int token = ++_stateAnimationToken;
		_stateAnimating = true;
		UpdateMaskVisibility();
		PreviewColumn.BeginAnimation(UIElement.OpacityProperty, null);
		_previewTranslate.BeginAnimation(TranslateTransform.XProperty, null);
		_previewTranslate.X = 0.0;
		PreviewColumn.Opacity = 1.0;
		double num = PreviewOffsetX();
		ApplyMatchColumns();
		BodyGrid.UpdateLayout();
		double num2 = PreviewOffsetX();
		double num3 = num - num2;
		_previewTranslate.X = num3;
		hide.BeginAnimation(UIElement.OpacityProperty, null);
		show.BeginAnimation(UIElement.OpacityProperty, null);
		hideTranslate.BeginAnimation(TranslateTransform.XProperty, null);
		showTranslate.BeginAnimation(TranslateTransform.XProperty, null);
		hide.Visibility = Visibility.Visible;
		hide.Opacity = 1.0;
		hideTranslate.X = 0.0;
		hide.IsHitTestVisible = false;
		show.Visibility = Visibility.Collapsed;
		show.Opacity = 0.0;
		showTranslate.X = 0.0;
		show.IsHitTestVisible = false;
		double direction = ((target == MainWindowState.InMatch) ? 1 : (-1));
		CubicEase ease = new CubicEase
		{
			EasingMode = EasingMode.EaseOut
		};
		DoubleAnimation animation = new DoubleAnimation(num3, 0.0, StateTransitionDuration)
		{
			EasingFunction = ease
		};
		_previewTranslate.BeginAnimation(TranslateTransform.XProperty, animation);
		DoubleAnimation doubleAnimation = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(90L));
		DoubleAnimation animation2 = new DoubleAnimation(0.0, -18.0 * direction, TimeSpan.FromMilliseconds(90L))
		{
			EasingFunction = ease
		};
		doubleAnimation.Completed += (object? _, EventArgs _) =>
		{
			if (token == _stateAnimationToken)
			{
				hide.BeginAnimation(UIElement.OpacityProperty, null);
				hideTranslate.BeginAnimation(TranslateTransform.XProperty, null);
				hide.Visibility = Visibility.Collapsed;
				hide.Opacity = 1.0;
				hideTranslate.X = 0.0;
				show.Visibility = Visibility.Visible;
				show.Opacity = 0.0;
				showTranslate.X = 18.0 * direction;
				DoubleAnimation doubleAnimation2 = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(130L));
				DoubleAnimation animation3 = new DoubleAnimation(18.0 * direction, 0.0, TimeSpan.FromMilliseconds(130L))
				{
					EasingFunction = ease
				};
				doubleAnimation2.Completed += (object? obj, EventArgs e) =>
				{
					if (token == _stateAnimationToken)
					{
						show.BeginAnimation(UIElement.OpacityProperty, null);
						showTranslate.BeginAnimation(TranslateTransform.XProperty, null);
						show.Opacity = 1.0;
						showTranslate.X = 0.0;
						PreviewColumn.BeginAnimation(UIElement.OpacityProperty, null);
						_previewTranslate.BeginAnimation(TranslateTransform.XProperty, null);
						_previewTranslate.X = 0.0;
						PreviewColumn.Opacity = 1.0;
						show.IsHitTestVisible = true;
						_stateAnimating = false;
						UpdateMaskVisibility();
					}
				};
				show.BeginAnimation(UIElement.OpacityProperty, doubleAnimation2);
				showTranslate.BeginAnimation(TranslateTransform.XProperty, animation3);
			}
		};
		hide.BeginAnimation(UIElement.OpacityProperty, doubleAnimation);
		hideTranslate.BeginAnimation(TranslateTransform.XProperty, animation2);
	}

	private void UpdateMaskVisibility()
	{
		if (PreMatchMask != null)
		{
			bool flag = _preMatchMasked && _matchState == MainWindowState.PreMatch && !_stateAnimating;
			PreMatchMask.Visibility = ((!flag) ? Visibility.Collapsed : Visibility.Visible);
			PreMatchPanelHost.IsEnabled = !flag;
			if (flag)
			{
				ReEditButton.Focus();
			}
		}
	}

	private void ImportTeamFromFile(PreMatchTeam team)
	{
		ImportTeamFromFile(team.Index);
	}

	public void ImportTeamFromFile(int teamIndex)
	{
		string text = null;
		try
		{
			OpenFileDialog openFileDialog = new OpenFileDialog
			{
				Title = $"导入队伍{Math.Clamp(teamIndex, 0, 1) + 1}信息（一个文件 = 一支队伍）",
				Filter = "队伍信息文件 (*.xlsx;*.json)|*.xlsx;*.json|Excel 工作簿 (*.xlsx)|*.xlsx|JSON 队伍文件 (*.json)|*.json|所有文件 (*.*)|*.*",
				InitialDirectory = AppPaths.BaseDirectory,
				CheckFileExists = true
			};
			if (openFileDialog.ShowDialog(this) == true)
			{
				text = openFileDialog.FileName;
			}
		}
		catch
		{
		}
		if (!string.IsNullOrEmpty(text))
		{
			ImportTeamFromFile(teamIndex, text);
		}
	}

	public bool ImportTeamFromFile(int teamIndex, string file)
	{
		if (teamIndex < 0 || teamIndex >= _project.PreMatch.Teams.Count)
		{
			SetStatus($"导入队伍信息失败：没有第 {teamIndex + 1} 支队伍");
			return false;
		}
		TeamImportResult teamImportResult = PreMatchTeamFile.Import(file, teamIndex);
		if (!teamImportResult.Success || teamImportResult.Team == null)
		{
			SetStatus("导入队伍信息失败（" + System.IO.Path.GetFileName(file) + "）：" + teamImportResult.Describe());
			return false;
		}
		PreMatchTeam team = teamImportResult.Team;
		PreMatchTeam preMatchTeam = _project.PreMatch.Teams[teamIndex];
		preMatchTeam.Name = team.Name;
		if (teamImportResult.HasThemeColor)
		{
			preMatchTeam.ThemeColor = team.ThemeColor;
		}
		preMatchTeam.ImageUri = (teamImportResult.HasImage ? team.ImageUri : null);
		preMatchTeam.Survivors.Clear();
		foreach (PreMatchPlayer survivor in team.Survivors)
		{
			preMatchTeam.Survivors.Add(new PreMatchPlayer
			{
				Name = survivor.Name,
				Camp = PlayerCamp.Sur,
				ImageUri = survivor.ImageUri
			});
		}
		preMatchTeam.Hunters.Clear();
		foreach (PreMatchPlayer hunter in team.Hunters)
		{
			preMatchTeam.Hunters.Add(new PreMatchPlayer
			{
				Name = hunter.Name,
				Camp = PlayerCamp.Hun,
				ImageUri = hunter.ImageUri
			});
		}
		while (preMatchTeam.Survivors.Count < 4)
		{
			preMatchTeam.Survivors.Add(new PreMatchPlayer
			{
				Camp = PlayerCamp.Sur
			});
		}
		while (preMatchTeam.Hunters.Count < 1)
		{
			preMatchTeam.Hunters.Add(new PreMatchPlayer
			{
				Camp = PlayerCamp.Hun
			});
		}
		RefreshPreMatchCards();
		UpdatePreMatchConfirmState();
		string text = ((teamImportResult.Issues.Count > 0) ? (" 提示：" + teamImportResult.Describe()) : string.Empty);
		SetStatus($"已导入队伍{teamIndex + 1}：{preMatchTeam.DisplayName} · 求生者 {preMatchTeam.Survivors.Count} 名 / 监管者 {preMatchTeam.Hunters.Count} 名" + (teamImportResult.HasImage ? (" · 队徽 " + preMatchTeam.ImageUri) : string.Empty) + text);
		return true;
	}

	private void OnConsoleClick(object sender, RoutedEventArgs e)
	{
		if (_consoleWindow == null)
		{
			_consoleWindow = new ConsoleWindow(this)
			{
				Owner = this
			};
			_consoleWindow.Closed += (object? _, EventArgs _) =>
			{
				_consoleWindow = null;
			};
			_consoleWindow.Show();
			SetStatus("已打开控制台：规则编辑与游戏信息编辑各开独立窗口，输出与诊断在控制台里。");
		}
		else
		{
			if (_consoleWindow.WindowState == WindowState.Minimized)
			{
				_consoleWindow.WindowState = WindowState.Normal;
			}
			_consoleWindow.Activate();
		}
	}

	private void OnNotImplementedClick(object sender, RoutedEventArgs e)
	{
		SetStatus("该功能尚未实现");
	}

	private void OnNotImplementedClick(object sender, MouseButtonEventArgs e)
	{
		SetStatus("该功能尚未实现");
	}

	private void OnStreamClick(object sender, RoutedEventArgs e)
	{
		ToggleStream();
	}

	private void OnAddWindowClick(object sender, RoutedEventArgs e)
	{
		ChooseVideoSourceType();
	}

	private void OnAddInputClick(object sender, RoutedEventArgs e)
	{
		ChooseAudioSourceType();
	}

	private void CheckProcessIntegrity()
	{
		if (!EnvironmentProbe.IsBelowMedium)
		{
			IntegrityWarningText.Visibility = Visibility.Collapsed;
			return;
		}
		IntegrityWarningText.Text = "⚠ 进程完整性 " + EnvironmentProbe.IntegrityName(EnvironmentProbe.CurrentIntegrity) + "：WGC 被系统拒绝，已用 BitBlt（点我看解决办法）";
		IntegrityWarningText.Visibility = Visibility.Visible;
		SetStatus("窗口捕捉会回退到 BitBlt：当前进程完整性低于 Medium。点状态栏右侧的黄色提示查看修法。");
	}

	private void OnIntegrityWarningClick(object sender, MouseButtonEventArgs e)
	{
		ShowIntegrityHelp();
	}

	public void ShowIntegrityHelp()
	{
		switch (IntegrityDialog.Show(this, MigrationHelper.Explain(AppPaths.BaseDirectory)))
		{
		case IntegrityDialog.IntegrityChoice.Migrate:
			try
			{
				string text = MigrationHelper.WriteScript();
				TrySetClipboard(text);
				MigrationHelper.RevealInExplorer(text);
				SetStatus("已生成迁移脚本（路径已复制到剪贴板）：" + text);
				MessageBox.Show(this, "已在资源管理器里选中迁移脚本：\n" + text + "\n\n双击它即可把程序复制到：\n" + MigrationHelper.DefaultTargetDirectory + "\n然后以 Medium 完整性启动（那个位置没有 Low 标签，WGC 就能正常工作）。\n\n为什么不自动搬：Low 完整性进程写不进普通目录，也无法提升自己的完整性 —— 这是 Windows 的规则。", "迁移脚本已生成", MessageBoxButton.OK, MessageBoxImage.Asterisk);
				break;
			}
			catch (Exception ex)
			{
				MessageBox.Show(this, "生成迁移脚本失败：" + ex.Message, "失败", MessageBoxButton.OK, MessageBoxImage.Hand);
				break;
			}
		case IntegrityDialog.IntegrityChoice.CopyFixCommand:
			TrySetClipboard(MigrationHelper.FixCommandFor(AppPaths.BaseDirectory));
			SetStatus("修复命令已复制到剪贴板。");
			break;
		}
	}

	private void TrySetClipboard(string text)
	{
		try
		{
			Clipboard.SetText(text);
		}
		catch
		{
		}
	}

	public void ExportDiagnosticBundle()
	{
		string targetPath = null;
		try
		{
			SaveFileDialog saveFileDialog = new SaveFileDialog
			{
				Title = "导出诊断包",
				FileName = DiagnosticBundle.DefaultFileName,
				DefaultExt = ".zip",
				Filter = "诊断包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
				InitialDirectory = System.IO.Path.GetDirectoryName(DiagnosticBundle.DefaultPath())
			};
			if (saveFileDialog.ShowDialog(this) == true)
			{
				targetPath = saveFileDialog.FileName;
			}
		}
		catch
		{
		}
		try
		{
			string text = DiagnosticBundle.Create(_project, targetPath);
			SetStatus("诊断包已导出：" + text);
			MigrationHelper.RevealInExplorer(text);
		}
		catch (Exception ex)
		{
			SetStatus("导出诊断包失败：" + ex.Message);
			MessageBox.Show(this, "导出诊断包失败：" + ex.Message + "\n\n可以改用命令行（不需要界面）：\n\"" + Environment.ProcessPath + "\" --selftest bundle", "失败", MessageBoxButton.OK, MessageBoxImage.Hand);
		}
	}

	public void OpenRecordingFolder()
	{
		try
		{
			string text = AppPaths.EnsureRecordingDirectory();
			MigrationHelper.RevealInExplorer(text);
			SetStatus("录制目录：" + text);
		}
		catch (Exception ex)
		{
			SetStatus("打开录制目录失败：" + ex.Message);
		}
	}

	private void AttachProject(DirectorProject project)
	{
		_project = project;
		_newCountdownInitialized = false;
		if (!App.AutomationMode)
		{
			_project.LiveControl.Auto = false;
		}
		_masterChannel.Attach(_project.Audio.Mixer);
		_project.Audio.Start();
		_audioFlowPlayer?.Dispose();
		_audioFlowPlayer = new AudioFlowPlayer(_project);
		_outputHub = new OutputHub(_project.Audio);
		_outputHub.ApplyOutputSettings(_project.RecordFps, _project.StreamFps);
		_outputHub.Start();
		_previewSink = new PreviewVideoSink(_outputHub.Compositor.Width, _outputHub.Compositor.Height);
		_previewSink.FrameReady += OnPreviewFrameReady;
		_outputHub.AddVideoSink(_previewSink);
		try
		{
			_overlaySnapshot = new OverlaySnapshot(_project);
			_overlayRenderer = new OverlayRenderer(_project.Overlay, _overlaySnapshot);
			_overlaySnapshot.SnapshotChanged += OnOverlaySnapshotChanged;
			_project.Overlay.PropertyChanged += OnOverlayConfigPropertyChanged;
			_project.Overlay.Layers.CollectionChanged += OnOverlayLayersChanged;
			AttachOverlayLayerSubscriptions();
			_previewSink.IncludeOverlay = true;
			BuildOverlayPhaseMenu();
			UpdateOverlayModeUi();
			RefreshOverlayFrame();
			InitLiveControl();
		}
		catch (Exception ex)
		{
			DetachOverlay();
			SetStatus("控件初始化失败（其余功能照常）：" + ex.Message);
		}
		_project.Audio.Monitor.StatusChanged += OnMonitorStatusChanged;
		_project.SourcesChanged += OnSourcesChanged;
		_project.CurrentSceneChanged += OnCurrentSceneChanged;
		_project.VideoSourceRemoved += OnVideoSourceRemoved;
		_project.PreMatch.PropertyChanged += OnPreMatchPropertyChanged;
		_project.PropertyChanged += OnProjectPropertyChanged;
		if (!_project.GameDataLoaded)
		{
			_project.LoadGameRules();
		}
		foreach (string loadWarning in _project.LoadWarnings)
		{
			SetStatus("工程提示：" + loadWarning);
		}
		UpdateProjectView();
		RebuildPreview();
		UpdatePreviewInfo();
		RebuildPreMatchPanel();
		ReloadSchedulePanel();
		_preMatchMasked = false;
		SwitchMatchState(MainWindowState.PreMatch, animate: false);
		OnMonitorStatusChanged();
		SyncButtonTexts();
		ProjectAttached?.Invoke();
	}

	private void DetachProject()
	{
		if (_project == null)
		{
			return;
		}
		StopStandalonePreviewAudio();
		_audioFlowPlayer?.Dispose();
		_audioFlowPlayer = null;
		if (_recorder != null)
		{
			_recorder.Stop();
			_recorder.Dispose();
			_recorder = null;
		}
		_recorderAutoStarted = false;
		if (_streamSink != null)
		{
			_streamSink.Stop();
			_streamSink.Dispose();
			_streamSink = null;
		}
		if (_previewSink != null)
		{
			_previewSink.FrameReady -= OnPreviewFrameReady;
			_previewSink.Stop();
			_outputHub?.RemoveVideoSink(_previewSink);
			_previewSink = null;
		}
		DetachOverlay();
		_outputHub?.Dispose();
		_outputHub = null;
		_project.Audio.Monitor.StatusChanged -= OnMonitorStatusChanged;
		_project.SourcesChanged -= OnSourcesChanged;
		_project.CurrentSceneChanged -= OnCurrentSceneChanged;
		_project.VideoSourceRemoved -= OnVideoSourceRemoved;
		_project.PreMatch.PropertyChanged -= OnPreMatchPropertyChanged;
		_project.PropertyChanged -= OnProjectPropertyChanged;
		DisposePreview();
		_project.Audio.Dispose();
		foreach (DirectorSource item in _project.Sources.ToList())
		{
			item.Dispose();
		}
		SyncButtonTexts();
	}

	private void OnSourcesChanged()
	{
		UpdateProjectView();
		RebuildPreview();
		UpdatePreviewHint();
	}

	private void OnCurrentSceneChanged()
	{
		RebuildPreview();
	}

	private void UpdateProjectView()
	{
		DirectorScene? currentScene = _project.CurrentScene;
		IEnumerable<VideoSource> videoSources = currentScene != null
			? currentScene.Items.Select(item => item.Source).OfType<VideoSource>()
			: _project.Sources.OfType<VideoSource>();
		VideoSourceList.ItemsSource = videoSources
			.Select(source => new VideoSourceListItem(this, source))
			.ToList();
		_mixerFaderHeight = FaderHeightForCard(AudioStreamCard.ActualHeight);
		MasterStrip.FaderHeight = _mixerFaderHeight;
		AudioMixerStripFactory.Fill(MixerList, _project.Sources, RemoveSource, _mixerFaderHeight);
		UpdatePreviewHint();
	}

	internal static double FaderHeightForCard(double cardHeight)
	{
		if (!(cardHeight < 1.0))
		{
			return Math.Clamp(cardHeight - 146.0, 34.0, 100.0);
		}
		return 34.0;
	}

	private void OnAudioStreamCardSizeChanged(object sender, SizeChangedEventArgs e)
	{
		if (!e.HeightChanged)
		{
			return;
		}
		double num = FaderHeightForCard(e.NewSize.Height);
		if (Math.Abs(num - _mixerFaderHeight) < 6.0)
		{
			return;
		}
		_mixerFaderHeight = num;
		if (Interlocked.Exchange(ref _mixerFillPending, 1) == 1)
		{
			return;
		}
		Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
		{
			Interlocked.Exchange(ref _mixerFillPending, 0);
			if (_project != null)
			{
				MasterStrip.FaderHeight = _mixerFaderHeight;
				AudioMixerStripFactory.Fill(MixerList, _project.Sources, RemoveSource, _mixerFaderHeight);
			}
		}));
	}

	private void UpdatePreviewHint()
	{
		int num = _project.Sources.OfType<VideoSource>().Count();
		PreviewHintText.Visibility = ((num != 0) ? Visibility.Collapsed : Visibility.Visible);
	}

	private void OnVideoSourceRemoved(VideoSource source)
	{
		if (_selectedItem != null && _selectedItem.Source.Id == source.Id)
		{
			_selectedItem = null;
		}
	}

	private void RebuildPreview()
	{
		UnsubscribeSceneItems();
		DirectorScene currentScene = _project.CurrentScene;
		if (currentScene == null)
		{
			ClearSelection();
			_outputHub?.UpdateScene(null);
			return;
		}
		if (_selectedItem != null && !currentScene.Items.Contains(_selectedItem))
		{
			_selectedItem = null;
		}
		foreach (SceneItem item in currentScene.Items)
		{
			item.PropertyChanged += OnSceneItemChanged;
			_subscribedSceneItems.Add(item.SourceId);
		}
		UpdatePreviewOverlay();
		UpdatePreviewHint();
		RefreshLiveScene();
	}

	private void UnsubscribeSceneItems()
	{
		DirectorScene currentScene = _project.CurrentScene;
		if (currentScene != null)
		{
			foreach (SceneItem item in currentScene.Items)
			{
				item.PropertyChanged -= OnSceneItemChanged;
			}
		}
		_subscribedSceneItems.Clear();
	}

	private void DisposePreview()
	{
		UnsubscribeSceneItems();
		_selectedItem = null;
		_dragItem = null;
		_dragStartTransform = null;
		_selectionBox = null;
		_selectionHandles.Clear();
		if (PreviewOverlay != null)
		{
			PreviewOverlay.Children.Clear();
		}
		if (PreviewComposite != null)
		{
			PreviewComposite.Source = null;
		}
		_previewBitmap = null;
		_previewPixels = null;
		_previewVersion = 0L;
	}

	private void OnSceneItemChanged(object? sender, PropertyChangedEventArgs e)
	{
		UpdatePreviewOverlay();
	}

	internal double PreviewScale()
	{
		try
		{
			Rect rect = PreviewCanvas.TransformToAncestor(PreviewPane).TransformBounds(new Rect(0.0, 0.0, 1920.0, 1080.0));
			if (rect.Width > 1.0)
			{
				return rect.Width / 1920.0;
			}
		}
		catch
		{
		}
		double num = PreviewPane.ActualWidth - 8.0;
		if (!(num > 1.0))
		{
			return 1.0;
		}
		return num / 1920.0;
	}

	private void EnsurePreviewOverlay()
	{
		if (_selectionBox == null && PreviewOverlay != null)
		{
			Brush stroke = (TryFindResource("EdFactionSur") as Brush) ?? Brushes.DeepSkyBlue;
			_selectionBox = new Rectangle
			{
				Stroke = stroke,
				Fill = null,
				Visibility = Visibility.Collapsed
			};
			PreviewOverlay.Children.Add(_selectionBox);
			for (int i = 0; i < 8; i++)
			{
				Rectangle rectangle = new Rectangle
				{
					Fill = Brushes.White,
					Stroke = stroke,
					Visibility = Visibility.Collapsed
				};
				PreviewOverlay.Children.Add(rectangle);
				_selectionHandles.Add(rectangle);
			}
		}
	}

	private void UpdatePreviewOverlay()
	{
		EnsurePreviewOverlay();
		if (_selectionBox == null)
		{
			return;
		}
		if (_selectedItem == null || !(_selectedItem.Source is VideoSource) || !_selectedItem.Visible)
		{
			_selectionBox.Visibility = Visibility.Collapsed;
			{
				foreach (Rectangle selectionHandle in _selectionHandles)
				{
					selectionHandle.Visibility = Visibility.Collapsed;
				}
				return;
			}
		}
		SourceTransform transform = _selectedItem.Transform;
		double num = PreviewScale();
		double strokeThickness = 2.0 / num;
		double num2 = SourceTransformEditor.HandleRadius(num);
		_selectionBox.Visibility = Visibility.Visible;
		_selectionBox.Width = Math.Max(0.0, transform.W);
		_selectionBox.Height = Math.Max(0.0, transform.H);
		_selectionBox.StrokeThickness = strokeThickness;
		Canvas.SetLeft(_selectionBox, transform.X);
		Canvas.SetTop(_selectionBox, transform.Y);
		IReadOnlyList<(TransformHandle, double, double)> readOnlyList = SourceTransformEditor.Handles(transform);
		for (int i = 0; i < _selectionHandles.Count; i++)
		{
			Rectangle rectangle = _selectionHandles[i];
			if (i >= readOnlyList.Count)
			{
				rectangle.Visibility = Visibility.Collapsed;
				continue;
			}
			(TransformHandle, double, double) tuple = readOnlyList[i];
			double item = tuple.Item2;
			double item2 = tuple.Item3;
			rectangle.Visibility = Visibility.Visible;
			rectangle.Width = num2 * 2.0;
			rectangle.Height = num2 * 2.0;
			rectangle.StrokeThickness = Math.Max(1.0 / num, 0.5);
			Canvas.SetLeft(rectangle, item - num2);
			Canvas.SetTop(rectangle, item2 - num2);
		}
	}

	private void SelectItem(SceneItem item)
	{
		_selectedItem = item;
		UpdatePreviewOverlay();
	}

	private void ClearSelection()
	{
		_selectedItem = null;
		UpdatePreviewOverlay();
	}

	private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		Point position = e.GetPosition(PreviewCanvas);
		DirectorScene currentScene = _project.CurrentScene;
		if (currentScene == null)
		{
			return;
		}
		double handleRadius = SourceTransformEditor.HandleRadius(PreviewScale());
		if (_selectedItem != null)
		{
			TransformHandle transformHandle = SourceTransformEditor.HitTest(_selectedItem.Transform, position.X, position.Y, handleRadius);
			if (transformHandle != TransformHandle.None)
			{
				BeginPreviewDrag(_selectedItem, transformHandle, position);
				e.Handled = true;
				return;
			}
		}
		SceneItem sceneItem = null;
		SceneItem[] visibleItems = BuildVisibleLiveSceneSnapshot(out _);
		for (int num = visibleItems.Length - 1; num >= 0; num--)
		{
			SceneItem sceneItem2 = visibleItems[num];
			if (sceneItem2.Source is VideoSource && SourceTransformEditor.HitTest(sceneItem2.Transform, position.X, position.Y, handleRadius) != TransformHandle.None)
			{
				sceneItem = sceneItem2;
				break;
			}
		}
		if (sceneItem == null)
		{
			ClearSelection();
			return;
		}
		SelectItem(sceneItem);
		if (SourceTransformEditor.HitTest(sceneItem.Transform, position.X, position.Y, handleRadius) == TransformHandle.Body)
		{
			BeginPreviewDrag(sceneItem, TransformHandle.Body, position);
		}
		e.Handled = true;
	}

	private void BeginPreviewDrag(SceneItem item, TransformHandle handle, Point point)
	{
		_selectedItem = item;
		_dragItem = item;
		_dragHandle = handle;
		_dragStartTransform = item.Transform;
		_dragStartPoint = point;
		UpdatePreviewOverlay();
		PreviewCanvas.CaptureMouse();
	}

	private void OnPreviewMouseMove(object sender, MouseEventArgs e)
	{
		if (_dragItem != null && !(_dragStartTransform == null))
		{
			if (e.LeftButton != MouseButtonState.Pressed)
			{
				EndPreviewDrag();
				return;
			}
			Point position = e.GetPosition(PreviewCanvas);
			double deltaX = position.X - _dragStartPoint.X;
			double deltaY = position.Y - _dragStartPoint.Y;
			bool keepAspect = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
			bool snap = (Keyboard.Modifiers & ModifierKeys.Alt) == 0;
			_dragItem.Transform = ((_dragHandle == TransformHandle.Body) ? SourceTransformEditor.Move(_dragStartTransform, deltaX, deltaY, snap) : SourceTransformEditor.Resize(_dragStartTransform, _dragHandle, deltaX, deltaY, keepAspect, snap));
			UpdatePreviewOverlay();
			e.Handled = true;
		}
	}

	private void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		if (_dragItem != null)
		{
			EndPreviewDrag();
			e.Handled = true;
		}
	}

	private void OnPreviewLostMouseCapture(object sender, MouseEventArgs e)
	{
	}

	private void EndPreviewDrag()
	{
		_dragItem = null;
		_dragHandle = TransformHandle.None;
		_dragStartTransform = null;
		if (PreviewCanvas != null && PreviewCanvas.IsMouseCaptured)
		{
			PreviewCanvas.ReleaseMouseCapture();
		}
	}

	private void OnOverlaySnapshotChanged(object? sender, EventArgs e)
	{
		RefreshOverlayFrame();
	}

	private void RefreshOverlayFrame()
	{
		if (_overlaySnapshot == null || _overlayRenderer == null)
		{
			return;
		}
		try
		{
			OverlayRenderFrame frame = _overlayRenderer.Render();
			_outputHub?.UpdateOverlays(frame);
			if (_previewSink != null)
			{
				_previewSink.IncludeOverlay = true;
			}
			UpdateOverlayPhaseStatus();
			StartOverlayFadeIfNeeded();
		}
		catch (Exception ex)
		{
			SetStatus("控件刷新失败（已跳过这一帧）：" + ex.Message);
		}
	}

	private void OnOverlayConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == "PreviewHidden")
		{
			if (_previewSink != null)
			{
				_previewSink.IncludeOverlay = true;
			}
		}
		else
		{
			UpdateOverlayModeUi();
			RefreshOverlayFrame();
		}
	}

	private void OnOverlayLayersChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		AttachOverlayLayerSubscriptions();
		RefreshOverlayFrame();
	}

	private void OnOverlayLayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		RefreshOverlayFrame();
	}

	private void AttachOverlayLayerSubscriptions()
	{
		DetachOverlayLayerSubscriptions();
		foreach (OverlayLayer layer in _project.Overlay.Layers)
		{
			layer.PropertyChanged += OnOverlayLayerPropertyChanged;
			_overlayLayerSubscriptions.Add(layer);
		}
	}

	private void DetachOverlayLayerSubscriptions()
	{
		foreach (OverlayLayer overlayLayerSubscription in _overlayLayerSubscriptions)
		{
			overlayLayerSubscription.PropertyChanged -= OnOverlayLayerPropertyChanged;
		}
		_overlayLayerSubscriptions.Clear();
	}

	private void DetachOverlay()
	{
		StopOverlayFade();
		if (_overlaySnapshot != null)
		{
			_overlaySnapshot.SnapshotChanged -= OnOverlaySnapshotChanged;
			_overlaySnapshot.Dispose();
			_overlaySnapshot = null;
		}
		_overlayRenderer = null;
		_project.Overlay.PropertyChanged -= OnOverlayConfigPropertyChanged;
		_project.Overlay.Layers.CollectionChanged -= OnOverlayLayersChanged;
		DetachOverlayLayerSubscriptions();
		_outputHub?.UpdateOverlays(null);
	}

	private void EnableNewFlowLayout()
	{
		if (!_newFlowLayout)
		{
			_newFlowLayout = true;
			InMatchColumnHost.Visibility = Visibility.Visible;
			PreMatchPanelHost.Visibility = Visibility.Collapsed;
			BackStrip.Visibility = Visibility.Collapsed;
			ScheduleColumn.Width = new GridLength(0.0);
			BackStripColumn.Width = new GridLength(0.0);
			NewFlowShell.Visibility = Visibility.Collapsed;
			NewFlowControl.Visibility = Visibility.Visible;
			FlowRail.Visibility = Visibility.Collapsed;
			FlowEditStepCombo.Visibility = Visibility.Collapsed;
			FlowEditAllButton.Visibility = Visibility.Collapsed;
			FlowNextHalfButton.Visibility = Visibility.Collapsed;
			Grid.SetColumn(PreviewColumn, 1);
			Grid.SetColumnSpan(PreviewColumn, 2);
			UpdateNewFlowChrome();
		}
	}

	internal void EnableNewFlowLayoutForProbe()
	{
		EnableNewFlowLayout();
	}

	internal void JumpFlowStateForProbe(FlowStepKind kind)
	{
		EnsureFlowLoopAligned();
		_flowLoop.SetPosition(kind, _flowLoop.BoNumber, _flowLoop.Half);
		ApplyFlowLoop(FlowMoveResult.Moved);
	}

	private void WireNewFlowControl()
	{
		if (_newFlowWired)
		{
			return;
		}
		_newFlowWired = true;
		NewFlowControl.PlayerInfoRequested += () =>
		{
			OnPlayerInfoClick(this, new RoutedEventArgs());
		};
		NewFlowControl.ReshootScoresRequested += () =>
		{
			OnNewReshootClick(this, new RoutedEventArgs());
		};
		NewFlowControl.EmergencyStopRequested += () =>
		{
			LiveToggleEmergency();
		};
		NewFlowControl.StreamSelectionRequested += () =>
		{
			OpenLiveStreamDialog();
		};
		NewFlowControl.PreviousRequested += () =>
		{
			EnsureFlowLoopAligned();
			ApplyFlowLoop(_flowLoop.Previous());
		};
		NewFlowControl.NextRequested += () =>
		{
			EnsureFlowLoopAligned();
			if (_flowLoop.Current == FlowStepKind.Gameplay)
			{
				_schedulePanel?.CommitScoreForNextState();
			}
			_schedulePanel?.CommitCurrentCardSideEffects();
			ApplyFlowLoop(_flowLoop.Next());
		};
		NewFlowControl.JumpRequested += () =>
		{
			OnNewJumpClick(this, new RoutedEventArgs());
		};
		NewFlowControl.WaitRequested += ToggleNewFlowWait;
		NewFlowControl.RotationChanged += () =>
		{
			UpdateNewFlowChrome();
		};
		NewFlowControl.RotationApplied += (boNumber, teamIndex, camp, from, to) =>
		{
			_schedulePanel?.RecordRotation(boNumber, teamIndex, camp, from, to);
			_schedulePanel?.RefreshOnFieldForBo(boNumber);
		};
		NewFlowControl.MapPickTeamRequested += teamIndex => SetBoMapPickTeam(CurrentBoNumber(), teamIndex);
		NewFlowControl.SurvivorTeamRequested += teamIndex => SetBoSurvivorTeam(CurrentBoNumber(), teamIndex);
		NewFlowControl.HunterTeamRequested += teamIndex => SetBoSurvivorTeam(CurrentBoNumber(), 1 - teamIndex);
		NewFlowControl.AudioBoSourceRequested += (cue, sourceName) =>
		{
			_project.AudioFlow[cue].SetPerBoSource(CurrentBoNumber(), sourceName);
			_audioFlowPlayer?.Refresh(_flowLoop.Current, CurrentBoNumber());
			SetStatus($"{cue.Label()}：BO{CurrentBoNumber()} 使用「{sourceName}」");
		};
		NewFlowControl.StateRequested += (FlowStepKind kind) =>
		{
			EnsureFlowLoopAligned();
			_flowLoop.SetPosition(kind, _flowLoop.BoNumber, _flowLoop.Half);
			ApplyFlowLoop(FlowMoveResult.Moved);
		};
		NewFlowControl.SubstageRequested += (int index) =>
		{
			if (index >= 0 && index < _stateCardIndices.Count && _schedulePanel != null)
			{
				_schedulePanel.GoToCard(_stateCardIndices[index]);
			}
		};
	}

	private void ToggleNewFlowWait()
	{
		if (_project == null) return;
		LiveControlState live = _project.LiveControl;

		if (!_newFlowWaiting)
		{
			// 只在这一刻读取右栏倒计时一次；不写 OpeningCountdownSeconds，也不保存工程。
			_newFlowWaitSegment = live.Segment;
			_newFlowWaitStep = live.StepIndex;
			_newFlowWaitLabel = string.IsNullOrWhiteSpace(_lastFlowStepTitle) ? live.SegmentLabel : _lastFlowStepTitle;
			_newFlowWaitCountdownOverride = NewFlowControl.CountdownSeconds;
			_newFlowWaiting = true;
			NewFlowControl.SetWaitState(waiting: true, _newFlowWaitLabel);
			LiveJumpTo(LiveSegment.Opening, 1);
			SetStatus($"等待：倒计时 {NewFlowControl.CountdownSeconds / 60} 分 {NewFlowControl.CountdownSeconds % 60} 秒；流程状态未变");
		}
		else
		{
			_newFlowWaiting = false;
			_newFlowWaitCountdownOverride = null;
			NewFlowControl.SetWaitState(waiting: false);
			LiveJumpTo(_newFlowWaitSegment, _newFlowWaitStep);
			live.CountdownRemainingSeconds = _project.OpeningCountdownSeconds;
			SetStatus("等待结束：已恢复原流与控件");
		}
	}

	private void UpdateNewFlowChrome()
	{
		if (!_newFlowLayout)
		{
			return;
		}
		LiveControlState liveControlState = _project?.LiveControl ?? new LiveControlState();
		NewFlowControl.SetEmergencyState(liveControlState.EmergencyPaused);
		NewPrevButton.IsEnabled = liveControlState.Segment != LiveSegment.Opening;
		NewNextButton.Content = ((liveControlState.CurrentStep?.Name == "BO 比分") ? "下一BO" : "下一状态");
		NewJumpButton.Content = "跳转至：" + liveControlState.SegmentLabel;
		NewOnFieldText.Text = $"当前上场：{liveControlState.SegmentLabel} · {liveControlState.CurrentStreamRole.Label()} · {liveControlState.CurrentStep?.Name ?? "无控件"}";
		if (_project == null)
		{
			NewFlowControl.SetOnFieldText("当前上场：—");
			return;
		}
		MatchHalf? activeHalf = _project.Schedule.ActiveHalf;
		object obj;
		if (activeHalf.HasValue)
		{
			MatchHalf valueOrDefault = activeHalf.GetValueOrDefault();
			obj = _project.Schedule.Find(_project.Schedule.ActiveBoNumber ?? 1, valueOrDefault);
		}
		else
		{
			obj = null;
		}
		MatchHalfRecord matchHalfRecord = (MatchHalfRecord)obj;
		if (matchHalfRecord == null && _schedulePanel != null)
		{
			(int, MatchHalf) selected = _schedulePanel.Selected;
			matchHalfRecord = _project.Schedule.Find(selected.Item1, selected.Item2) ?? _schedulePanel.CurrentRecord;
		}
		if (matchHalfRecord == null)
		{
			NewFlowControl.SetOnFieldText("当前上场：尚未进入赛程");
		}
		else
		{
			PreMatchTeam survivorTeam = matchHalfRecord.TeamForCamp(_project.PreMatch, PlayerCamp.Sur);
			PreMatchTeam hunterTeam = matchHalfRecord.TeamForCamp(_project.PreMatch, PlayerCamp.Hun);
			string hunterId = ((matchHalfRecord.OnFieldHunterId.Length > 0) ? matchHalfRecord.OnFieldHunterId : string.Empty);
			NewFlowControl.SetOnField(survivorTeam, matchHalfRecord.OnFieldSurvivorIds, hunterTeam, hunterId);
		}
		if (!_newCountdownInitialized)
		{
			NewFlowControl.SetCountdown(_project.OpeningCountdownSeconds);
			_newCountdownInitialized = true;
		}
	}

	private void OnNewReshootClick(object sender, RoutedEventArgs e)
	{
		if (_project == null)
		{
			return;
		}
		if (_lootMode)
		{
			_lootPanel?.ShowGameplay();
			SetStatus("摸金模式：已切换到摸金赛果录入");
			return;
		}
		List<MatchHalfRecord> list = (from r in _project.Schedule.InOrder()
			where r.Settled
			select r).ToList();
		if (list.Count == 0)
		{
			SetStatus("重填赛果：还没有已确认半场");
			return;
		}
		FlowReshootWindow flowReshootWindow = new FlowReshootWindow((MatchHalfRecord record, int home, int away) =>
		{
			record.SetTeamScores(home, away);
			record.Settle();
			ApplyLiveControl("重填赛果：已更新并重算比分");
			UpdateNewFlowChrome();
			SetStatus($"重填赛果：BO{record.BoNumber} · {((record.Half == MatchHalf.Upper) ? "上半场" : "下半场")} 已更新为 {home}:{away}");
		});
		flowReshootWindow.Owner = this;
		flowReshootWindow.SetRecords(list);
		flowReshootWindow.Show();
	}

	private void OnNewEmergencyClick(object sender, RoutedEventArgs e)
	{
		LiveToggleEmergency();
	}

	private void OnNewStreamClick(object sender, RoutedEventArgs e)
	{
		OpenLiveStreamDialog();
	}

	private void EnsureFlowLoopAligned()
	{
		if (!_flowLoopAligned && _project != null)
		{
			FlowStepKind current = FlowStepCatalog.All.FirstOrDefault((FlowStepDefinition s) => s.Title == _lastFlowStepTitle)?.Kind ?? FlowStepKind.PreMatch;
			int boNumber = _project.Schedule.ActiveBoNumber ?? 1;
			MatchHalf valueOrDefault = _project.Schedule.ActiveHalf.GetValueOrDefault();
			_flowLoop.SetPosition(current, boNumber, valueOrDefault);
			_flowLoop.BestOf = Math.Max(1, _project.PreMatch.BestOf);
			_flowLoopAligned = true;
		}
	}

	private (LiveSegment Segment, int Step) LiveTargetFor(FlowStepKind kind)
	{
		return kind switch
		{
			FlowStepKind.PreMatch => (Segment: LiveSegment.Opening, Step: 0), 
			FlowStepKind.MapBp => (Segment: LiveSegment.BanPick, Step: 0), 
			FlowStepKind.RoleBp => (Segment: LiveSegment.BanPick, Step: 1), 
			FlowStepKind.Selection => (Segment: LiveSegment.InGame, Step: 0), 
			FlowStepKind.Transition => (Segment: LiveSegment.InGame, Step: 1), 
			FlowStepKind.TransitionVideo => (Segment: LiveSegment.InGame, Step: 2), 
			FlowStepKind.Gameplay => (Segment: LiveSegment.InGame, Step: 3), 
			FlowStepKind.PostGame => (Segment: LiveSegment.PostGame, Step: 0), 
			FlowStepKind.BoScore => (Segment: LiveSegment.PostGame, Step: 1), 
			_ => (Segment: LiveSegment.Opening, Step: 0), 
		};
	}

	private void ApplyFlowLoop(FlowMoveResult result)
	{
		switch (result)
		{
		case FlowMoveResult.Blocked:
			SetStatus("流程：该半场第一步，不能继续上一步");
			return;
		case FlowMoveResult.SeriesEnd:
			NewFlowControl.SetNextEnabled(enabled: false);
			SetStatus($"流程：系列赛结束（BO{_flowLoop.BestOf} 已完成）");
			UpdateNewFlowChrome();
			return;
		}
		NewFlowControl.SetNextEnabled(enabled: true);
		if ((uint)(result - 1) <= 1u && _schedulePanel != null)
		{
			_schedulePanel.Select(_flowLoop.BoNumber, _flowLoop.Half);
		}
		(LiveSegment, int) tuple = LiveTargetFor(_flowLoop.Current);
		LiveJumpTo(tuple.Item1, tuple.Item2);
		_audioFlowPlayer?.ApplyFlow(_flowLoop.Current, _flowLoop.BoNumber);
		UpdateFlowRail();
		UpdateNewFlowChrome();
		FlowStepKind syncKind = _flowLoop.Current;
		Dispatcher.BeginInvoke((Action)(() =>
		{
			SyncStateCard(syncKind);
		}), DispatcherPriority.Background);
		string title = FlowStepCatalog.Of(_flowLoop.Current).Title;
		SetStatus(result switch
		{
			FlowMoveResult.HalfChanged => $"流程：已进入 BO{_flowLoop.BoNumber} 下半场 · {title}", 
			FlowMoveResult.BoChanged => $"流程：已进入 BO{_flowLoop.BoNumber} 赛前准备", 
			_ => "流程：" + title, 
		});
	}

	private void OnNewPrevClick(object sender, RoutedEventArgs e)
	{
		EnsureFlowLoopAligned();
		ApplyFlowLoop(_flowLoop.Previous());
	}

	private void OnNewNextClick(object sender, RoutedEventArgs e)
	{
		EnsureFlowLoopAligned();
		if (_flowLoop.Current == FlowStepKind.Gameplay)
		{
			_schedulePanel?.CommitScoreForNextState();
		}
		ApplyFlowLoop(_flowLoop.Next());
	}

	private void OnNewJumpClick(object sender, RoutedEventArgs e)
	{
		if (_project != null)
		{
			EnsureFlowLoopAligned();
			List<string> labels = FlowStepCatalog.All.Select((FlowStepDefinition s) => s.Title).ToList();
			int item = FlowStepCatalog.All.Select((FlowStepDefinition s, int i) => (s: s, i: i)).FirstOrDefault(((FlowStepDefinition s, int i) x) => x.s.Title == _lastFlowStepTitle).i;
			FlowJumpWindow flowJumpWindow = new FlowJumpWindow(labels, item, (int index) =>
			{
				FlowStepKind kind = FlowStepCatalog.All[index].Kind;
				_flowLoop.SetPosition(kind, _flowLoop.BoNumber, _flowLoop.Half);
				ApplyFlowLoop(FlowMoveResult.Moved);
				SetStatus("已跳转：" + labels[index] + "（已填数据保留）");
			});
			flowJumpWindow.Owner = this;
			flowJumpWindow.Show();
		}
	}

	private void OnNewWaitClick(object sender, RoutedEventArgs e)
	{
		SetStatus("等待：待接入临时开场视频+倒计时");
	}

	internal void OpenPlayerInfoForProbe()
	{
		OnPlayerInfoClick(this, new RoutedEventArgs());
	}

	internal void ClosePlayerInfoForProbe()
	{
		_playerInfoWindow?.Close();
	}

	private void DetachPreMatchConfirmForDialog()
	{
		if (ConfirmPreMatchButton.Parent is not Panel parent) return;
		_preMatchConfirmParent = parent;
		_preMatchConfirmIndex = parent.Children.IndexOf(ConfirmPreMatchButton);
		if (_preMatchConfirmIndex >= 0) parent.Children.Remove(ConfirmPreMatchButton);
	}

	private void ReattachPreMatchConfirmAfterDialog()
	{
		if (_preMatchConfirmParent != null && !_preMatchConfirmParent.Children.Contains(ConfirmPreMatchButton))
		{
			_preMatchConfirmParent.Children.Insert(
				Math.Min(Math.Max(0, _preMatchConfirmIndex), _preMatchConfirmParent.Children.Count),
				ConfirmPreMatchButton);
		}
		_preMatchConfirmParent = null;
		_preMatchConfirmIndex = -1;
	}

	private void OnPlayerInfoClick(object sender, RoutedEventArgs e)
	{
		if (_lootMode)
		{
			SetStatus("摸金模式不显示选手信息");
			return;
		}
		if (_playerInfoWindow != null)
		{
			_playerInfoWindow.Activate();
			return;
		}
		_playerInfoBackup = _project.PreMatch.Clone();
		Visibility visibility = PreMatchPanelHost.Visibility;
		BodyGrid.Children.Remove(PreMatchPanelHost);
		PreMatchPanelHost.Visibility = Visibility.Visible;
		_preMatchMasked = false;
		PreMatchPanelHost.IsHitTestVisible = true;
		PreMatchPanelHost.IsEnabled = true;
		// 赛前面板自带的「确认」用于主窗口进入赛程；弹窗里直接删除，
		// 只保留底部的取消 / 确定。
		DetachPreMatchConfirmForDialog();
		PlayerInfoWindow window = new PlayerInfoWindow(
			PreMatchPanelHost,
			new PreMatchStartersEditor(_project.PreMatch))
		{
			Owner = this
		};
		window.ValidateBeforeConfirm = () =>
		{
			_schedulePanel?.ApplyBoSettings(CurrentBoNumber());
			return _schedulePanel?.ConfirmOnFieldForDialog() ?? true;
		};
		_playerInfoWindow = window;
		window.Confirmed += () =>
		{
			_playerInfoBackup = null;
			_schedulePanel?.ApplyBoSettings(CurrentBoNumber());
			SetStatus("选手信息已更新");
		};
		window.Cancelled += () =>
		{
			if (_playerInfoBackup != null)
			{
				_project.PreMatch.CopyFrom(_playerInfoBackup);
				RefreshPreMatchCards();
				SetStatus("选手信息修改已取消");
			}
			_playerInfoBackup = null;
		};
		window.Closed += (object? _, EventArgs _) =>
		{
			if (_playerInfoWindow == window)
			{
				_playerInfoWindow = null;
				window.Content = null;
				Dispatcher.BeginInvoke((Action)(() =>
				{
					if (IsLoaded)
					{
						DetachFromLogicalParent(PreMatchPanelHost);
						if (!BodyGrid.Children.Contains(PreMatchPanelHost))
						{
							BodyGrid.Children.Add(PreMatchPanelHost);
							Grid.SetColumn(PreMatchPanelHost, 1);
						}
						PreMatchPanelHost.Visibility = visibility;
						UpdateFlowRail();
						ReattachPreMatchConfirmAfterDialog();
						// 弹窗关闭后恢复主窗口状态机对赛前面板的命中/启用控制，
						// 不能把弹窗里临时打开的 IsHitTestVisible 永久留在主窗口。
						ApplyMatchStateVisuals();
						// 部分 Windows/WPF 组合下，关闭 Owner 弹窗会把主窗口压到最小化；
						// 关闭选手信息后明确还原并激活主窗口，避免看起来像被最小化。
						if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
						Activate();
					}
				}), DispatcherPriority.Background);
			}
		};
		window.Show();
	}

	private static void DetachFromLogicalParent(UIElement element)
	{
		DependencyObject parent = LogicalTreeHelper.GetParent(element);
		if (!(parent is Panel panel))
		{
			if (!(parent is ContentControl contentControl))
			{
				if (!(parent is Decorator decorator))
				{
					if (parent is ContentPresenter contentPresenter && contentPresenter.Content == element)
					{
						contentPresenter.Content = null;
					}
				}
				else if (decorator.Child == element)
				{
					decorator.Child = null;
				}
			}
			else if (contentControl.Content == element)
			{
				contentControl.Content = null;
			}
		}
		else
		{
			panel.Children.Remove(element);
		}
	}

	private void OnStandalonePreviewClick(object sender, RoutedEventArgs e)
	{
		ToggleStandalonePreview();
	}

	private void OnRightOnlyCloseClick(object sender, RoutedEventArgs e)
	{
		ExitRightOnlyMode();
	}

	private void ToggleRightOnlyMode()
	{
		if (_rightOnlyMode) ExitRightOnlyMode();
		else EnterRightOnlyMode();
	}

	private void EnterRightOnlyMode()
	{
		if (_rightOnlyMode) return;
		_rightOnlyMode = true;

		_rightOnlyTopBarVisibility = TopBar.Visibility;
		_rightOnlyFooterVisibility = StreamInfoBar.Visibility;
		TopBar.Visibility = Visibility.Collapsed;
		StreamInfoBar.Visibility = Visibility.Collapsed;
		RightOnlyHeader.Visibility = Visibility.Visible;

		_rightOnlyChildVisibility.Clear();
		foreach (UIElement child in BodyGrid.Children)
		{
			_rightOnlyChildVisibility[child] = child.Visibility;
			if (!ReferenceEquals(child, NewFlowControl)) child.Visibility = Visibility.Collapsed;
		}
		NewFlowControl.Visibility = Visibility.Visible;

		_rightOnlyColumnWidths.Clear();
		foreach (ColumnDefinition column in BodyGrid.ColumnDefinitions)
			_rightOnlyColumnWidths[column] = column.Width;
		BodyGrid.ColumnDefinitions[0].Width = new GridLength(0);
		BodyGrid.ColumnDefinitions[1].Width = new GridLength(0);
		BodyGrid.ColumnDefinitions[2].Width = new GridLength(0);
		BodyGrid.ColumnDefinitions[3].Width = new GridLength(1, GridUnitType.Star);

		_rightOnlyFlowColumn = Grid.GetColumn(NewFlowControl);
		_rightOnlyFlowSpan = Grid.GetColumnSpan(NewFlowControl);
		Grid.SetColumn(NewFlowControl, 0);
		Grid.SetColumnSpan(NewFlowControl, 4);

		_rightOnlyWindowState = WindowState;
		_rightOnlyWindowWidth = Width;
		_rightOnlyWindowHeight = Height;
		_rightOnlyWindowLeft = Left;
		_rightOnlyWindowTop = Top;
		_rightOnlyWindowMinWidth = MinWidth;
		_rightOnlyWindowMinHeight = MinHeight;

		if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
		MinWidth = 620;
		MinHeight = 640;
		Width = 620;
		double workHeight = SystemParameters.WorkArea.Height;
		Height = Math.Min(workHeight - 20, Math.Max(Height, 820));
		Left = Math.Max(SystemParameters.WorkArea.Left + 20,
			Math.Min(Left, SystemParameters.WorkArea.Right - Width - 20));
		Top = Math.Max(SystemParameters.WorkArea.Top + 20,
			Math.Min(Top, SystemParameters.WorkArea.Bottom - Height - 20));

		RightOnlyMatchText.Text = CurrentMatchText.Text;
		RightOnlyStreamButton.Content = StreamButtonText;
	}

	private void ExitRightOnlyMode()
	{
		if (!_rightOnlyMode) return;
		_rightOnlyMode = false;

		foreach (var pair in _rightOnlyChildVisibility) pair.Key.Visibility = pair.Value;
		foreach (var pair in _rightOnlyColumnWidths) pair.Key.Width = pair.Value;
		Grid.SetColumn(NewFlowControl, _rightOnlyFlowColumn);
		Grid.SetColumnSpan(NewFlowControl, _rightOnlyFlowSpan);

		TopBar.Visibility = _rightOnlyTopBarVisibility;
		StreamInfoBar.Visibility = _rightOnlyFooterVisibility;
		RightOnlyHeader.Visibility = Visibility.Collapsed;

		MinWidth = _rightOnlyWindowMinWidth;
		MinHeight = _rightOnlyWindowMinHeight;
		Width = _rightOnlyWindowWidth;
		Height = _rightOnlyWindowHeight;
		Left = _rightOnlyWindowLeft;
		Top = _rightOnlyWindowTop;
		WindowState = _rightOnlyWindowState;
	}

	internal void ToggleStandalonePreview()
	{
		if (_standalonePreview != null)
		{
			_standalonePreview.Close();
			return;
		}
		StandalonePreviewWindow window = new StandalonePreviewWindow(_previewBitmap);
		window.Closed += (object? _, EventArgs _) =>
		{
			if (_standalonePreview == window)
			{
				_standalonePreview = null;
				StopStandalonePreviewAudio();
				PreviewPane.Visibility = Visibility.Visible;
				StandalonePreviewHint.Visibility = Visibility.Collapsed;
				StandalonePreviewButton.Content = "独立预览";
				ExitRightOnlyMode();
			}
		};
		_standalonePreview = window;
		StartStandalonePreviewAudio();
		PreviewPane.Visibility = Visibility.Collapsed;
		StandalonePreviewHint.Visibility = Visibility.Visible;
		StandalonePreviewButton.Content = "关闭独立预览";
		window.Show();
	}

	/// <summary>给独立预览窗口挂一个与推流同一扇出点的音频输出端。</summary>
	private void StartStandalonePreviewAudio()
	{
		StopStandalonePreviewAudio();
		if (_project == null) return;

		var sink = new StandalonePreviewAudioSink(_project.MonitorDeviceId);
		try
		{
			sink.Start();
			if (!sink.IsActive)
			{
				SetStatus("独立预览音频：没有可用的输出设备，窗口仅显示画面");
				sink.Dispose();
				return;
			}

			if (_outputHub != null) _outputHub.AddAudioSink(sink);
			else _project.Audio.AddAudioSink(sink);
			_standalonePreviewAudio = sink;
		}
		catch (Exception ex)
		{
			sink.Dispose();
			SetStatus("独立预览音频启动失败：" + ex.Message);
		}
	}

	private void StopStandalonePreviewAudio()
	{
		StandalonePreviewAudioSink? sink = _standalonePreviewAudio;
		_standalonePreviewAudio = null;
		if (sink == null) return;
		try
		{
			if (_outputHub != null) _outputHub.RemoveAudioSink(sink);
			else _project?.Audio.RemoveAudioSink(sink);
		}
		catch
		{
			// 工程切换 / 音频引擎已释放时忽略
		}
		sink.Dispose();
	}

	private void BuildOverlayPhaseMenu()
	{
		if (OverlayPhaseMenuItems == null || OverlayPhaseMenuItems.Children.Count > 0)
		{
			return;
		}
		foreach (OverlayPhase item in OverlayPhaseLabels.All)
		{
			Button button = new Button
			{
				Content = item.Label(),
				Tag = item,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				HorizontalContentAlignment = HorizontalAlignment.Left,
				MinWidth = 132.0,
				Focusable = false
			};
			button.SetResourceReference(FrameworkElement.StyleProperty, "EdMenuItemButton");
			button.Click += OnOverlayPhaseMenuItemClick;
			OverlayPhaseMenuItems.Children.Add(button);
		}
	}

	private void UpdateOverlayModeUi()
	{
		HideOverlayPhaseMenu();
		UpdateOverlayPhaseStatus();
	}

	private void UpdateOverlayPhaseStatus()
	{
		if (OverlayPhaseStatusText != null)
		{
			UpdateLiveStatusText();
			SyncLiveSegmentWithPhase();
		}
	}

	private void OnOverlayPhaseMenuItemClick(object sender, RoutedEventArgs e)
	{
		if (sender is Button { Tag: var tag } && tag is OverlayPhase overlayPhase)
		{
			_project.Overlay.ManualPhase = overlayPhase;
			HideOverlayPhaseMenu();
			UpdateOverlayModeUi();
			SetStatus("控件：相位 = " + overlayPhase.Label());
		}
	}

	private void HideOverlayPhaseMenu()
	{
		if (OverlayPhaseMenu != null)
		{
			OverlayPhaseMenu.Visibility = Visibility.Collapsed;
		}
	}

	private void StartOverlayFadeIfNeeded()
	{
		if (_overlayRenderer == null || !_overlayRenderer.IsAnimating)
		{
			StopOverlayFade();
		}
		else if (_overlayFadeTimer == null)
		{
			_overlayFadeLastTicks = Stopwatch.GetTimestamp();
			_overlayFadeTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
			{
				Interval = TimeSpan.FromMilliseconds(16.666666666666668)
			};
			_overlayFadeTimer.Tick += OnOverlayFadeTick;
			_overlayFadeTimer.Start();
		}
	}

	private void OnOverlayFadeTick(object? sender, EventArgs e)
	{
		if (_overlayRenderer == null)
		{
			StopOverlayFade();
			return;
		}
		long timestamp = Stopwatch.GetTimestamp();
		double deltaMilliseconds = (double)(timestamp - _overlayFadeLastTicks) * 1000.0 / (double)Stopwatch.Frequency;
		_overlayFadeLastTicks = timestamp;
		_overlayRenderer.AdvanceTransition(deltaMilliseconds);
		RefreshOverlayFrame();
		if (!_overlayRenderer.IsAnimating)
		{
			StopOverlayFade();
		}
	}

	private void StopOverlayFade()
	{
		if (_overlayFadeTimer != null)
		{
			_overlayFadeTimer.Stop();
			_overlayFadeTimer.Tick -= OnOverlayFadeTick;
			_overlayFadeTimer = null;
		}
	}

	internal bool DeleteCustomOverlayLayer(OverlayLayer layer)
	{
		if (!OverlayEditor.CanDelete(layer))
		{
			SetStatus("控件：内置元素不能删除（可以隐藏）。");
			return false;
		}
		string imagePath = layer.ImagePath;
		if (!_project.Overlay.RemoveLayer(layer))
		{
			return false;
		}
		if (!string.IsNullOrWhiteSpace(imagePath))
		{
			OverlayLog.WriteOnce("image:keep:" + imagePath, "删除自定义图层时保留图片文件（可留可删，选择不删）：" + imagePath);
		}
		_overlayRenderer?.Invalidate(layer.Id);
		RefreshOverlayFrame();
		SetStatus("控件：已删除自定义元素「" + layer.DisplayName + "」（图片文件保留在 overlay\\images\\，未删除）");
		return true;
	}

	internal OverlayLayer? AddCustomOverlayLayerFromFile(string sourcePath)
	{
		OverlayImageImportResult overlayImageImportResult = OverlayImages.Import(sourcePath, "customImage");
		if (!overlayImageImportResult.Ok)
		{
			SetStatus("添加图片层失败：" + overlayImageImportResult.Error);
			return null;
		}
		OverlayLayer overlayLayer = _project.Overlay.AddCustomImageLayer(overlayImageImportResult.RelativePath);
		RefreshOverlayFrame();
		SetStatus($"控件：已添加图片元素「{overlayLayer.DisplayName}」→ {overlayImageImportResult.RelativePath}（640×360 居中、ZIndex {overlayLayer.ZIndex}）");
		return overlayLayer;
	}

	internal bool ApplyOverlayImageToLayer(OverlayLayer layer, string sourcePath)
	{
		if (layer == null)
		{
			return false;
		}
		if (layer.IsCore)
		{
			SetStatus("核心组件背景固定，不能更换（" + layer.DisplayName + "）。");
			return false;
		}
		string kindKey = (layer.IsCustom ? "customImage" : layer.Kind.JsonName());
		OverlayImageImportResult overlayImageImportResult = OverlayImages.Import(sourcePath, kindKey);
		if (!overlayImageImportResult.Ok)
		{
			SetStatus("图片未更改：" + overlayImageImportResult.Error);
			return false;
		}
		if (!_project.Overlay.TrySetImage(layer, overlayImageImportResult.RelativePath, out string error))
		{
			SetStatus(error ?? "图片未更改。");
			return false;
		}
		_overlayRenderer?.Invalidate(layer.Id);
		RefreshOverlayFrame();
		SetStatus("控件：" + (layer.IsCustom ? "图片元素" : "背景") + "已更换 → " + overlayImageImportResult.RelativePath);
		return true;
	}

	internal bool ResetOverlayImage(OverlayLayer layer)
	{
		if (layer == null)
		{
			return false;
		}
		if (layer.IsCore)
		{
			SetStatus("核心组件背景固定，不能更换（" + layer.DisplayName + "）。");
			return false;
		}
		string imagePath = layer.ImagePath;
		if (!_project.Overlay.TrySetImage(layer, null, out string error))
		{
			SetStatus(error ?? "图片未更改。");
			return false;
		}
		if (!string.IsNullOrWhiteSpace(imagePath))
		{
			OverlayLog.WriteOnce("image:keep:" + imagePath, "恢复默认背景时保留自定义图片文件（可留可删，选择不删）：" + imagePath);
		}
		_overlayRenderer?.Invalidate(layer.Id);
		RefreshOverlayFrame();
		SetStatus("控件：" + layer.DisplayName + " 已恢复内置背景（自定义文件保留在 overlay\\images\\，未删除）");
		return true;
	}

	private void OnPreviewFrameReady()
	{
		if (_previewSink == null || _previewUpdateQueued)
		{
			return;
		}
		_previewUpdateQueued = true;
		try
		{
			Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(UpdatePreviewImage));
		}
		catch
		{
			_previewUpdateQueued = false;
		}
	}

	private void UpdatePreviewImage()
	{
		_previewUpdateQueued = false;
		PreviewVideoSink previewSink = _previewSink;
		if (previewSink == null)
		{
			return;
		}
		int requiredBytes = previewSink.RequiredBytes;
		if (_previewPixels == null || _previewPixels.Length < requiredBytes)
		{
			_previewPixels = new byte[requiredBytes];
		}
		if (!previewSink.TryCopyTo(_previewPixels, out var width, out var height, out var stride, out var version) || (version == _previewVersion && _previewBitmap != null))
		{
			return;
		}
		_previewVersion = version;
		if (_previewBitmap == null || _previewBitmap.PixelWidth != width || _previewBitmap.PixelHeight != height)
		{
			_previewBitmap = new WriteableBitmap(width, height, 96.0, 96.0, PixelFormats.Bgra32, null);
			PreviewComposite.Source = _previewBitmap;
			PreviewComposite.Width = width;
			PreviewComposite.Height = height;
			if (_standalonePreview != null)
			{
				_standalonePreview.PreviewSource = _previewBitmap;
			}
		}
		_previewBitmap.WritePixels(new Int32Rect(0, 0, width, height), _previewPixels, stride, 0);
	}

	private void UpdatePreviewAspect()
	{
		double actualWidth = PreviewStage.ActualWidth;
		double actualHeight = PreviewStage.ActualHeight;
		if (!double.IsNaN(actualWidth) && !double.IsNaN(actualHeight) && !(actualWidth < 1.0) && !(actualHeight < 1.0))
		{
			double num = actualWidth;
			double num2 = num / 1.7777777777777777;
			if (num2 > actualHeight)
			{
				num2 = actualHeight;
				num = num2 * 1.7777777777777777;
			}
			PreviewPane.Width = Math.Max(1.0, num);
			PreviewPane.Height = Math.Max(1.0, num2);
			if (_selectionBox != null)
			{
				UpdatePreviewOverlay();
			}
		}
	}

	private void UpdateMediaPlaybackGates()
	{
		LiveControlState liveControl = _project.LiveControl;
		Guid? guid = null;
		if (liveControl.CurrentStreamRole != LiveStreamRole.None)
		{
			string text = liveControl.StreamIdFor(liveControl.CurrentStreamRole);
			if (text != null && Guid.TryParse(text, out var result))
			{
				guid = result;
			}
		}
		foreach (DirectorSource source in _project.Sources)
		{
			if (!(source is MediaVideoSource mediaVideoSource))
			{
				continue;
			}
			bool flag = guid == mediaVideoSource.Id;
			mediaVideoSource.SetPlaybackGate(flag);
			foreach (MediaAudioSource item in _project.MediaAudioSourcesFor(mediaVideoSource))
			{
				item.SetPlaybackGate(flag && item.Enabled);
			}
		}
	}

	internal void UpdateMediaPlaybackGatesForProbe()
	{
		UpdateMediaPlaybackGates();
	}

	internal (bool Gate, string Status, long Frames) MediaVideoGateForProbe(MediaVideoSource video)
	{
		return (Gate: video.ShouldPlay, Status: video.Status, Frames: video.DecodedFrames);
	}

	internal (bool Gate, string Status) MediaAudioGateForProbe(MediaAudioSource audio)
	{
		return (Gate: audio.ShouldPlay, Status: audio.Status);
	}

	private void UpdatePreviewInfo()
	{
		UpdateMediaPlaybackGates();
		DirectorScene currentScene = _project.CurrentScene;
		VideoSource videoSource = ((currentScene != null) ? currentScene.Items.Select((SceneItem i) => i.Source).OfType<VideoSource>().FirstOrDefault((VideoSource s) => s.FrameCount > 0) : null);
		string text = ((videoSource == null) ? "预览画布 1920x1080 · 暂无画面" : $"{videoSource.Name} · {videoSource.FrameWidth}x{videoSource.FrameHeight} · {videoSource.MeasuredFps:0.0} fps");
		text = OutputSettingsSummary + "\u3000|\u3000" + text;
		if (_outputHub != null)
		{
			text += ((_outputHub.VideoSinks.Count == 0) ? "\u3000|\u3000输出层：无输出端（未做任何合成）" : $"\u3000|\u3000输出层 {_outputHub.FramesDelivered} 帧已送出（合成 {_outputHub.FramesComposed} / 空闲 {_outputHub.IdleTicks} / 跳过 {_outputHub.FramesSkipped}）");
		}
		if (_recorder != null)
		{
			text += $"\u3000|\u3000录制中 {_recorder.VideoFrames} 帧 → {System.IO.Path.GetFileName(_recorder.OutputPath)}";
		}
		if (_streamSink != null)
		{
			text += $"\u3000|\u3000推流中 {_streamSink.VideoFrames} 帧（丢 {_streamSink.VideoDropped}）";
		}
		PreviewInfoText.Text = text;
	}

	private void OnMeterTick(object? sender, EventArgs e)
	{
		_project.Audio.Mixer.MasterMeter.Decay(0.033f);
		foreach (AudioSourceBase item in _project.Sources.OfType<AudioSourceBase>())
		{
			item.Meter.Decay(0.033f);
		}
		_masterChannel.Refresh();
		LevelMeterControl.InvalidateAll();
		UpdatePreviewInfo();
	}

	private void OnMonitorStatusChanged()
	{
		MonitorStatusText.Text = _project.Audio.Monitor.Status;
		try
		{
			MMDevice mMDevice = AudioDevices.Open(DataFlow.Render, _project.MonitorDeviceId);
			using (mMDevice)
			{
				_masterChannel.KindText = ((mMDevice == null) ? "无输出设备" : $"{mMDevice.AudioClient.MixFormat.SampleRate} Hz");
			}
		}
		catch
		{
			_masterChannel.KindText = "未启动";
		}
		_ = MonitorButtonText;
		SyncButtonTexts();
	}

	private void SyncButtonTexts()
	{
		StreamButton.Content = StreamButtonText;
		if (RightOnlyStreamButton != null) RightOnlyStreamButton.Content = StreamButtonText;
	}

	public void SetStatus(string text)
	{
		StatusMessage = text;
		StatusText.Text = text;
		StatusChanged?.Invoke(text);
	}

	public void PopulateDemoSources()
	{
		try
		{
			WindowInfo windowInfo = WindowEnumerator.Enumerate().FirstOrDefault((WindowInfo w) => !w.IsMinimized && w.Bounds.Width > 400);
			if (windowInfo != null)
			{
				_project.AddWindowCapture(windowInfo);
				_project.AddApplicationAudio(windowInfo);
			}
			AudioDeviceInfo audioDeviceInfo = AudioDevices.Outputs().FirstOrDefault();
			if (audioDeviceInfo != null)
			{
				_project.AddAudioOutputLoopback(audioDeviceInfo.Id, audioDeviceInfo.FriendlyName);
			}
			AudioDeviceInfo audioDeviceInfo2 = AudioDevices.Inputs().FirstOrDefault();
			if (audioDeviceInfo2 != null)
			{
				_project.AddAudioInput(audioDeviceInfo2.Id, audioDeviceInfo2.FriendlyName);
			}
			List<AudioSourceBase> list = _project.Sources.OfType<AudioSourceBase>().ToList();
			if (list.Count > 1)
			{
				list[1].VolumeDb = -12.0;
			}
			if (list.Count > 2)
			{
				list[2].VolumeDb = -6.0;
			}
			if (list.Count > 3)
			{
				list[3].Muted = true;
			}
			SetStatus($"演示源已添加（{_project.Sources.Count} 个）");
		}
		catch (Exception ex)
		{
			SetStatus("演示源添加失败：" + ex.Message);
		}
	}

	public void PopulateLinkedDemoSources(string? titleKeyword = null, bool raiseTarget = false)
	{
		try
		{
			WindowInfo windowInfo = (from w in WindowEnumerator.Enumerate()
				where !w.IsMinimized && w.Bounds.Width > 400 && !string.IsNullOrWhiteSpace(w.Title)
				where string.IsNullOrWhiteSpace(titleKeyword) || w.Title.Contains(titleKeyword, StringComparison.OrdinalIgnoreCase)
				orderby w.ProcessName.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ? 1 : 0, w.Title.Length
				select w).FirstOrDefault();
			if (windowInfo == null)
			{
				SetStatus("演示源添加失败：没有找到可用的窗口");
				return;
			}
			if (raiseTarget)
			{
				NativeMethods.SetForegroundWindow(windowInfo.Handle);
			}
			VideoSource videoSource = _project.AddWindowCapture(windowInfo);
			ApplicationAudioSource applicationAudioSource = _project.AddLinkedApplicationAudio(videoSource, windowInfo);
			AudioSourceBase audioSourceBase = _project.AddApplicationAudio(windowInfo);
			if (applicationAudioSource != null)
			{
				applicationAudioSource.VolumeDb = -10.0;
			}
			audioSourceBase.VolumeDb = -18.0;
			string value = applicationAudioSource?.Name ?? "未添加";
			SetStatus($"演示源：窗口捕捉 {videoSource.Name} · 联动音频 {value} · 独立应用音频 {audioSourceBase.Name}");
		}
		catch (Exception ex)
		{
			SetStatus("演示源添加失败：" + ex.Message);
		}
	}

	internal void ClearSourcesForScreenshot()
	{
		foreach (DirectorSource item in _project.Sources.ToList())
		{
			_project.Remove(item);
		}
		SetStatus("截图模式：已清空源");
	}

	public void AddWindowCaptureSource()
	{
		IReadOnlyList<WindowInfo> readOnlyList = WindowEnumerator.Enumerate();
		if (readOnlyList.Count == 0)
		{
			MessageBox.Show(this, "没有找到可捕捉的窗口。", "没有窗口", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		PickerWindow pickerWindow = BuildWindowPicker("添加窗口捕捉", WindowCaptureHeader(), "同时捕捉此窗口的音频", readOnlyList, includeDisplays: true);
		pickerWindow.Owner = this;
		if (pickerWindow.ShowDialog() != true || pickerWindow.Selected == null)
		{
			return;
		}
		if (pickerWindow.Selected.Value is DisplayInfo display)
		{
			DisplayCaptureSource displayCaptureSource = AddDisplayCaptureForProbe(display);
			SetStatus($"已添加显示器捕捉：{displayCaptureSource.Name}（{displayCaptureSource.NativeSize.Width}×{displayCaptureSource.NativeSize.Height}，整屏 BitBlt）");
		}
		else if (pickerWindow.Selected.Value is WindowInfo window)
		{
			WarnIfMinimized(window);
			bool option = pickerWindow.GetOption("audio");
			var (videoSource, applicationAudioSource) = AddWindowCaptureForProbe(window, option);
			if (applicationAudioSource != null)
			{
				SetStatus("已添加窗口捕捉，并联动它的音频：" + videoSource.Name + " / " + applicationAudioSource.Name);
				return;
			}
			if (option)
			{
				SetStatus("窗口画面已添加；但本系统不支持按进程抓音频，未能同时添加联动音频。");
				return;
			}
			SetStatus($"已添加窗口捕捉：{videoSource.Name}（{videoSource.Status}）");
		}
	}

	internal (VideoSource Video, ApplicationAudioSource? Audio) AddWindowCaptureForProbe(WindowInfo window, bool alsoAudio)
	{
		VideoSource videoSource = _project.AddWindowCapture(window);
		ApplicationAudioSource item = (alsoAudio ? _project.AddLinkedApplicationAudio(videoSource, window) : null);
		return (Video: videoSource, Audio: item);
	}

	internal DisplayCaptureSource AddDisplayCaptureForProbe(DisplayInfo display)
	{
		return _project.AddDisplayCapture(display);
	}

	internal PickerWindow CreateVideoSourceTypePicker()
	{
		PickerItem[] items = new PickerItem[3]
		{
			new PickerItem("窗口 / 显示器捕捉", VideoSourceChoice.Window),
			new PickerItem("视频文件（mp4 / mkv / mov …）", VideoSourceChoice.VideoFile),
			new PickerItem("图片文件（png / jpg / bmp …）", VideoSourceChoice.ImageFile)
		};
		return new PickerWindow("添加视频流", "选择视频流的来源类型。视频文件与图片文件是本版新增：把本地媒体当成一路画面源。", items);
	}

	public void ChooseVideoSourceType()
	{
		PickerWindow pickerWindow = CreateVideoSourceTypePicker();
		pickerWindow.Owner = this;
		if (pickerWindow.ShowDialog() != true)
		{
			return;
		}
		object obj = pickerWindow.Selected?.Value;
		if (obj is VideoSourceChoice)
		{
			switch ((VideoSourceChoice)obj)
			{
			case VideoSourceChoice.Window:
				AddWindowCaptureSource();
				break;
			case VideoSourceChoice.VideoFile:
				AddMediaVideoSource();
				break;
			case VideoSourceChoice.ImageFile:
				AddMediaImageSource();
				break;
			}
		}
	}

	public void AddMediaVideoSource()
	{
		var (text, loop) = MediaSourceDialog.Show(this, forVideo: true);
		if (!string.IsNullOrWhiteSpace(text))
		{
			MediaVideoSource mediaVideoSource = AddMediaVideoForProbe(text, loop);
			SetStatus($"已添加视频文件：{mediaVideoSource.Name}（{mediaVideoSource.Status}）");
		}
	}

	public void AddMediaImageSource()
	{
		string item = MediaSourceDialog.Show(this, forVideo: false).FilePath;
		if (!string.IsNullOrWhiteSpace(item))
		{
			ImageFileSource imageFileSource = AddMediaImageForProbe(item);
			SetStatus($"已添加图片文件：{imageFileSource.Name}（{imageFileSource.Status}）");
		}
	}

	internal MediaVideoSource AddMediaVideoForProbe(string path, bool loop)
	{
		return _project.AddMediaVideo(path, loop);
	}

	internal ImageFileSource AddMediaImageForProbe(string path)
	{
		return _project.AddMediaImage(path);
	}

	private void OnMediaSourceSettingsClick(object sender, RoutedEventArgs e)
	{
		if (sender is FrameworkElement { Tag: DirectorSource tag })
		{
			EditMediaSource(tag);
		}
	}

	internal void EditMediaSource(DirectorSource source)
	{
		if (!(source is MediaVideoSource mediaVideoSource))
		{
			if (source is ImageFileSource imageFileSource)
			{
				string item = MediaSourceDialog.Show(this, forVideo: false, imageFileSource.FilePath).FilePath;
				if (!string.IsNullOrWhiteSpace(item) && !string.Equals(item, imageFileSource.FilePath, StringComparison.OrdinalIgnoreCase))
				{
					imageFileSource.SetFile(item);
				}
				SetStatus($"图片文件：{imageFileSource.Name}（{imageFileSource.Status}）");
			}
			return;
		}
		var (text, loop) = MediaSourceDialog.Show(this, forVideo: true, mediaVideoSource.FilePath, mediaVideoSource.Loop);
		if (!string.IsNullOrWhiteSpace(text) && !string.Equals(text, mediaVideoSource.FilePath, StringComparison.OrdinalIgnoreCase))
		{
			mediaVideoSource.SetFile(text);
		}
		mediaVideoSource.SetLoop(loop);
		_project.SyncMediaAudioFor(mediaVideoSource);
		int count = _project.MediaAudioSourcesFor(mediaVideoSource).Count;
		SetStatus($"视频文件：{mediaVideoSource.Name}（{mediaVideoSource.Status}）" + ((count > 0) ? " · 声音已接入音频流" : " · 该文件没有音轨"));
	}

	internal PickerWindow CreateAudioSourceTypePicker()
	{
		PickerItem[] items = new PickerItem[5]
		{
			new PickerItem("音频输入", AudioSourceChoice.Input),
			new PickerItem("音频输出回环", AudioSourceChoice.OutputLoopback),
			new PickerItem("窗口音频", AudioSourceChoice.WindowAudio),
			new PickerItem("应用音频", AudioSourceChoice.ApplicationAudio),
			new PickerItem("音频文件", AudioSourceChoice.AudioFile)
		};
		return new PickerWindow("添加音频流", "选择音频流的来源类型。窗口音频只抓某个窗口的声音，不带画面。", items);
	}

	public void ChooseAudioSourceType()
	{
		PickerWindow pickerWindow = CreateAudioSourceTypePicker();
		pickerWindow.Owner = this;
		if (pickerWindow.ShowDialog() != true)
		{
			return;
		}
		object obj = pickerWindow.Selected?.Value;
		if (obj is AudioSourceChoice)
		{
			switch ((AudioSourceChoice)obj)
			{
			case AudioSourceChoice.Input:
				AddAudioInputSource();
				break;
			case AudioSourceChoice.OutputLoopback:
				AddAudioOutputLoopbackSource();
				break;
			case AudioSourceChoice.WindowAudio:
				AddWindowAudioSource();
				break;
			case AudioSourceChoice.ApplicationAudio:
				AddApplicationAudioSource();
				break;
			case AudioSourceChoice.AudioFile:
				AddAudioFileSource();
				break;
			}
		}
	}

	public void AddWindowAudioSource()
	{
		if (!WindowsCapabilities.SupportsProcessLoopback)
		{
			MessageBox.Show(this, WindowsCapabilities.ProcessLoopbackUnavailableReason, "本系统不支持", MessageBoxButton.OK, MessageBoxImage.Asterisk);
			return;
		}
		WindowInfo windowInfo = PickWindow("添加窗口音频", "选一个窗口，只抓它所属进程的声音（不带画面）。\n注意：粒度是进程（含子进程），不是单个标签页。" + WindowsExperimentalAudioNote(), out var _, null);
		if (!(windowInfo == null))
		{
			ApplicationAudioSource applicationAudioSource = AddWindowAudioForProbe(windowInfo);
			SetStatus($"已添加窗口音频：{applicationAudioSource.Name}（{applicationAudioSource.Status}）");
		}
	}

	private static string WindowsExperimentalAudioNote()
	{
		if (!string.IsNullOrWhiteSpace(WindowsCapabilities.ProcessLoopbackExperimentalNote))
		{
			return "\n\n" + WindowsCapabilities.ProcessLoopbackExperimentalNote;
		}
		return string.Empty;
	}

	internal ApplicationAudioSource AddWindowAudioForProbe(WindowInfo window)
	{
		return _project.AddWindowAudio(window);
	}

	public void AddApplicationAudioSource()
	{
		if (!WindowsCapabilities.SupportsProcessLoopback)
		{
			MessageBox.Show(this, WindowsCapabilities.ProcessLoopbackUnavailableReason, "本系统不支持", MessageBoxButton.OK, MessageBoxImage.Asterisk);
			return;
		}
		WindowInfo windowInfo = PickWindow("添加应用程序音频捕捉", "选一个窗口，抓它所属进程的声音（对应 OBS 的「应用程序音频捕捉」）。\n注意：粒度是进程（含子进程），不是单个标签页。" + WindowsExperimentalAudioNote(), out var _, null);
		if (!(windowInfo == null))
		{
			AudioSourceBase audioSourceBase = _project.AddApplicationAudio(windowInfo);
			SetStatus($"已添加应用音频：{audioSourceBase.Name}（{audioSourceBase.Status}）");
		}
	}

	public void AddAudioFileSource()
	{
		OpenFileDialog openFileDialog = new OpenFileDialog
		{
			Title = "添加音频文件",
			Filter = "音频文件|*.mp3;*.wav;*.m4a;*.aac;*.flac|所有文件|*.*",
			CheckFileExists = true,
			Multiselect = false
		};
		if (openFileDialog.ShowDialog(this) == true)
		{
			AudioFileSource audioFileSource = _project.AddAudioFile(openFileDialog.FileName);
			SetStatus("已添加音频文件：" + audioFileSource.Name + "（默认不播放，点 ▶ 调用）");
		}
	}

	public void AddAudioInputSource()
	{
		IReadOnlyList<AudioDeviceInfo> readOnlyList = AudioDevices.Inputs();
		if (readOnlyList.Count == 0)
		{
			MessageBox.Show(this, "系统里没有可用的音频输入设备。", "没有设备", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		PickerWindow pickerWindow = new PickerWindow("添加音频输入", "选择采集端点（麦克风 / 线路输入）。每一路加入后都有自己的推子。", readOnlyList.Select((AudioDeviceInfo d) => new PickerItem(d.Display, d)))
		{
			Owner = this
		};
		pickerWindow.RescanRequested += (PickerWindow p) =>
		{
			p.SetItems(from d in AudioDevices.Inputs()
				select new PickerItem(d.Display, d));
		};
		if (pickerWindow.ShowDialog() == true && !(pickerWindow.Selected == null))
		{
			AudioDeviceInfo audioDeviceInfo = (AudioDeviceInfo)pickerWindow.Selected.Value;
			AudioSourceBase audioSourceBase = _project.AddAudioInput(audioDeviceInfo.Id, audioDeviceInfo.FriendlyName);
			SetStatus($"已添加音频输入：{audioSourceBase.Name}（{audioSourceBase.Status}）");
		}
	}

	public void AddAudioOutputLoopbackSource()
	{
		IReadOnlyList<AudioDeviceInfo> readOnlyList = AudioDevices.Outputs();
		if (readOnlyList.Count == 0)
		{
			MessageBox.Show(this, "系统里没有可用的音频输出设备。", "没有设备", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		PickerWindow pickerWindow = new PickerWindow("添加音频输出回环", "抓整个输出设备上正在播放的声音（对应 OBS 的「音频输出捕捉」）。\n提示：把它和监听输出设到同一个设备会形成正反馈，默认请先别开监听。", readOnlyList.Select((AudioDeviceInfo d) => new PickerItem(d.Display, d)))
		{
			Owner = this
		};
		pickerWindow.RescanRequested += (PickerWindow p) =>
		{
			p.SetItems(from d in AudioDevices.Outputs()
				select new PickerItem(d.Display, d));
		};
		if (pickerWindow.ShowDialog() == true && !(pickerWindow.Selected == null))
		{
			AudioDeviceInfo audioDeviceInfo = (AudioDeviceInfo)pickerWindow.Selected.Value;
			AudioSourceBase audioSourceBase = _project.AddAudioOutputLoopback(audioDeviceInfo.Id, audioDeviceInfo.FriendlyName);
			SetStatus($"已添加音频输出回环：{audioSourceBase.Name}（{audioSourceBase.Status}）");
		}
	}

	private static string WindowCaptureHeader()
	{
		string text = (EnvironmentProbe.IsBelowMedium ? "注意：当前进程完整性低于 Medium，Windows 会拒绝 Windows.Graphics.Capture，窗口捕捉将自动回退到 BitBlt（能出画面，但抓不到独占全屏/硬件覆盖层）。点状态栏的黄色提示可以一键修复。" : "将使用 Windows.Graphics.Capture，能抓被遮挡窗口、独占全屏与硬件加速画面。");
		return "选择一个窗口做画面捕捉；列表里的「显示器 N (宽×高)」是**整屏采集**（BitBlt，不走 WGC）。\n" + text;
	}

	private PickerWindow BuildWindowPicker(string title, string header, string? audioOptionLabel, IReadOnlyList<WindowInfo>? windows = null, bool includeDisplays = false)
	{
		IReadOnlyList<WindowInfo> windows2 = windows ?? WindowEnumerator.Enumerate();
		PickerOption[] options = ((audioOptionLabel == null) ? null : new PickerOption[1]
		{
			new PickerOption("audio", audioOptionLabel, value: true)
		});
		PickerWindow pickerWindow = new PickerWindow(title, header, WindowPickerItems(windows2, includeDisplays), options);
		pickerWindow.RescanRequested += (PickerWindow p) =>
		{
			p.SetItems(WindowPickerItems(WindowEnumerator.Enumerate(), includeDisplays));
		};
		return pickerWindow;
	}

	private static IReadOnlyList<PickerItem> WindowPickerItems(IReadOnlyList<WindowInfo> windows, bool includeDisplays)
	{
		List<PickerItem> list = new List<PickerItem>();
		list.AddRange(windows.Select((WindowInfo w) => new PickerItem(w.Display, w)));
		if (includeDisplays)
		{
			list.AddRange(from d in DisplayEnumerator.Enumerate()
				select new PickerItem(d.Display, d));
		}
		return list;
	}

	internal PickerWindow CreateWindowCapturePicker()
	{
		return BuildWindowPicker("添加窗口捕捉", WindowCaptureHeader(), "同时捕捉此窗口的音频", null, includeDisplays: true);
	}

	private WindowInfo? PickWindow(string title, string header, out bool alsoAudio, string? audioOptionLabel)
	{
		alsoAudio = false;
		IReadOnlyList<WindowInfo> readOnlyList = WindowEnumerator.Enumerate();
		if (readOnlyList.Count == 0)
		{
			MessageBox.Show(this, "没有找到可捕捉的窗口。", "没有窗口", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return null;
		}
		PickerWindow pickerWindow = BuildWindowPicker(title, header, audioOptionLabel, readOnlyList);
		pickerWindow.Owner = this;
		if (pickerWindow.ShowDialog() != true || !(pickerWindow.Selected?.Value is WindowInfo windowInfo))
		{
			return null;
		}
		alsoAudio = audioOptionLabel != null && pickerWindow.GetOption("audio");
		WarnIfMinimized(windowInfo);
		return windowInfo;
	}

	private void WarnIfMinimized(WindowInfo window)
	{
		if (window.IsMinimized)
		{
			MessageBox.Show(this, "这个窗口当前是最小化的。Windows 的窗口捕捉在窗口最小化时拿不到画面，请先把窗口还原。", "窗口已最小化", MessageBoxButton.OK, MessageBoxImage.Exclamation);
		}
	}

	private void ReloadSchedulePanel()
	{
		if (_schedulePanel == null)
		{
			_schedulePanel = new SchedulePanel(ScheduleFrozenHost, ScheduleScroll, ScheduleHost, this);
			_schedulePanel.ManualReadyMode = false;
			_schedulePanel.ProgressChanged += OnScheduleProgressChanged;
			_schedulePanel.HalfSettled = OnHalfSettlementCompleted;
			OnScheduleProgressChanged(_schedulePanel.CurrentCardIndex, _schedulePanel.Cards.Count);
			Dispatcher.BeginInvoke(new Action(UpdateFlowRail), DispatcherPriority.Background);
		}
		else
		{
			_schedulePanel.Reload();
		}
	}

	private void OnScheduleProgressChanged(int index, int total)
	{
		CurrentProgressText.Text = ((total > 0) ? $"第 {index + 1} / {total} 张" : string.Empty);
		UpdateNewFlowChrome();
		if (!_syncingStateCard && _schedulePanel is { SingleCardMode: true })
		{
			// 卡片「确认」推进后，旧实现会把已操作过的卡片继续留在视野里，
			// 右侧中心就累计堆叠。新流程每个状态只显示当前这张功能卡。
			_schedulePanel.ApplySingleCardVisibility();
			FlowStepDefinition step = FlowStepCatalog.All.FirstOrDefault(s => s.Title == _lastFlowStepTitle);
			if (step != null) ApplyStateFooter(step.Kind);
		}
	}

	public void RefreshSchedulePanel()
	{
		_schedulePanel?.Refresh();
	}

	public void RefreshSchedulePanelPreservingPosition()
	{
		_schedulePanel?.RefreshPreservingPosition();
	}

	internal void SelectScheduleHalf(int boNumber, MatchHalf half)
	{
		_schedulePanel?.Select(boNumber, half);
	}

	internal bool BuildSchedulePickerWindow()
	{
		return _schedulePanel?.ExpandCurrentPicker() ?? false;
	}

	internal bool ExpandSchedulePickerIfNeeded()
	{
		return _schedulePanel?.ExpandCurrentPickerIfNeeded() ?? false;
	}

	internal string FilterCurrentPicker(string query)
	{
		return _schedulePanel?.FilterCurrentPicker(query) ?? string.Empty;
	}

	internal void ClickScheduleNext(int count)
	{
		for (int i = 0; i < count; i++)
		{
			_schedulePanel?.ClickNext();
		}
	}

	internal void ClickScheduleBack()
	{
		_schedulePanel?.ClickBack();
	}

	internal void GoToScheduleCard(int index)
	{
		_schedulePanel?.GoToCard(index);
	}

	internal bool GoToScheduleSettlementCard()
	{
		SchedulePanel schedulePanel = _schedulePanel;
		if (schedulePanel == null || schedulePanel.Cards.Count == 0)
		{
			return false;
		}
		schedulePanel.GoToCard(schedulePanel.Cards.Count - 1);
		return true;
	}

	internal bool ConfirmScheduleAdvance(string message)
	{
		return MessageBox.Show(this, message, "小分不合规", MessageBoxButton.YesNo, MessageBoxImage.Exclamation) == MessageBoxResult.Yes;
	}

	internal void SetScheduleColumnWidth(double width)
	{
		if (!(width < 120.0))
		{
			if (ScheduleColumn.Width.Value > 0.0)
			{
				ScheduleColumn.Width = new GridLength(width);
			}
			if (ScheduleRightColumn.Width.Value > 0.0)
			{
				ScheduleRightColumn.Width = new GridLength(width);
			}
		}
	}

	internal AudioMixerStrip? MixerStripForProbe(AudioSourceBase source)
	{
		return MixerList.Children.OfType<AudioMixerStrip>().FirstOrDefault((AudioMixerStrip strip) => strip.SourceForProbe == source);
	}

	internal int CountInMainTreeForProbe(FrameworkElement element)
	{
		return VisualDescendants(RootGrid).Count((DependencyObject d) => d == element) + ((RootGrid == element) ? 1 : 0);
	}

	internal void ApplyLiveControlForProbe()
	{
		ApplyLiveControl(null);
	}

	internal void LiveEnterOpeningForProbe()
	{
		Live.Auto = false;
		Live.JumpTo(LiveSegment.Opening, 1);
		ApplyLiveControl(null);
	}

	internal string BackClearsModelProbeForProbe()
	{
		return _schedulePanel?.ProbeBackClearsModel() ?? "没有赛程面板";
	}

	internal string AssignmentRefreshProbeForProbe()
	{
		return _schedulePanel?.ProbeAssignmentRefresh() ?? "没有赛程面板";
	}

	internal bool ApplyBlankScheduleOnStartupForProbe()
	{
		if (_project.Schedule.Halves.Count == 0)
		{
			return false;
		}
		_project.Schedule.Clear();
		ReloadSchedulePanel();
		ResetMatchProgressText();
		return true;
	}

	internal void SetLiveDrivenForProbe(bool driven)
	{
		_liveDrivenSuspendedForProbe = !driven;
		_applyingLiveControl = true;
		try
		{
			_project.Overlay.LiveDriven = driven;
			if (!driven)
			{
				_project.Overlay.LiveLayerIds = Array.Empty<string>();
				_project.Overlay.LiveSynthetic = LiveControlSynthetic.None;
			}
		}
		finally
		{
			_applyingLiveControl = false;
		}
		RefreshOverlayForProbe();
	}

	internal DirectorSource? FindSourceByIdForProbe(string raw)
	{
		if (!Guid.TryParse(raw, out var id))
		{
			return null;
		}
		return _project.Sources.FirstOrDefault((DirectorSource source) => source.Id == id);
	}

	private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
	{
		int count = VisualTreeHelper.GetChildrenCount(root);
		for (int i = 0; i < count; i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(root, i);
			yield return child;
			foreach (DependencyObject item in VisualDescendants(child))
			{
				yield return item;
			}
		}
	}

	internal void SetMapPickTeamForProbe(int index)
	{
		SetMapPickTeam(index);
	}

	internal int CheckScheduleTalents()
	{
		if (_schedulePanel == null)
		{
			return 0;
		}
		return _schedulePanel.CheckFirstTalentBoxes();
	}

	internal int CheckAllScheduleTalents()
	{
		if (_schedulePanel == null)
		{
			return 0;
		}
		return _schedulePanel.CheckAllTalentBoxes();
	}

	internal void RefreshOverlayForProbe()
	{
		_overlaySnapshot?.FlushPendingChanges();
		RefreshOverlayFrame();
	}

	internal void SetOverlayPreviewHiddenForProbe(bool hidden)
	{
		// 预览现在必须和推流同帧；这个旧探针保留为 no-op，避免自检/旧脚本编译失败。
		if (_previewSink != null) _previewSink.IncludeOverlay = true;
	}

	internal void HideOverlayControlPanelForProbe()
	{
		OverlayControlPanel.Visibility = Visibility.Collapsed;
		PreviewHintText.Visibility = Visibility.Collapsed;
	}

	private void InitLiveControl()
	{
		_project.LiveControl.PropertyChanged += OnLiveControlChanged;
		_project.PropertyChanged += OnProjectLivePropertyChanged;
		_liveCountdownTimer = new DispatcherTimer
		{
			Interval = TimeSpan.FromSeconds(1L)
		};
		_liveCountdownTimer.Tick += (object? _, EventArgs _) =>
		{
			TickLiveCountdown();
		};
		_liveCountdownTimer.Start();
		_liveCountdownSegment = _project.LiveControl.Segment;
		_project.LiveControl.CountdownRemainingSeconds = _project.OpeningCountdownSeconds;
		ApplyLiveControl("直播控件：已接管控件可见性");
	}

	internal void BindLiveStreamForProbe(LiveStreamRole role, VideoSource? source)
	{
		Live.BindStream(role, source?.Id);
		ApplyLiveControl(null);
	}

	private void OnLiveControlChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (!_applyingLiveControl)
		{
			ApplyLiveControl(null);
		}
	}

	private void OnProjectLivePropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (!(e.PropertyName != "OpeningCountdownSeconds"))
		{
			LiveControlState liveControl = _project.LiveControl;
			if (liveControl.Segment == LiveSegment.Opening)
			{
				liveControl.CountdownRemainingSeconds = _newFlowWaitCountdownOverride ?? _project.OpeningCountdownSeconds;
			}
			ApplyLiveControl(null);
		}
	}

	internal void ApplyLiveControl(string? status)
	{
		if (_applyingLiveControl)
		{
			return;
		}
		_applyingLiveControl = true;
		try
		{
			LiveControlState liveControl = _project.LiveControl;
			string text = liveControl.CurrentStep?.Name;
			bool flag = !string.Equals(text, _lastLiveStepName, StringComparison.Ordinal);
			bool num = flag && string.Equals(_lastLiveStepName, "转场视频", StringComparison.Ordinal) && string.Equals(text, "队伍一二得分", StringComparison.Ordinal);
			bool showsOpeningCountdown = liveControl.ShowsOpeningCountdown;
			if (showsOpeningCountdown && (_newFlowWaitCountdownOverride.HasValue || !_wasShowingOpeningCountdown | flag))
			{
				StopOpeningFade();
				_openingFadeCompleted = false;
				liveControl.CountdownRemainingSeconds = _newFlowWaitCountdownOverride ?? _project.OpeningCountdownSeconds;
				_project.Overlay.LiveSyntheticFade = 1.0;
			}
			_liveCountdownSegment = liveControl.Segment;
			_lastLiveStepName = text;
			_wasShowingOpeningCountdown = showsOpeningCountdown;
			OverlayConfig overlay = _project.Overlay;
			if (_liveDrivenSuspendedForProbe)
			{
				overlay.LiveDriven = false;
				overlay.LiveLayerIds = Array.Empty<string>();
				overlay.LiveSynthetic = LiveControlSynthetic.None;
			}
			else
			{
				overlay.LiveDriven = true;
				overlay.LiveLayerIds = liveControl.ActiveLayerIds.ToArray();
				overlay.LiveSynthetic = (liveControl.EmergencyPaused ? LiveControlSynthetic.TechPause : (liveControl.ShowsOpeningCountdown ? LiveControlSynthetic.OpeningCountdown : LiveControlSynthetic.None));
			}
			overlay.LiveCountdownText = DirectorProject.FormatCountdown(liveControl.CountdownRemainingSeconds);
			UpdateLiveStatusText();
			RefreshOverlayForProbe();
			RefreshLiveScene();
			if (num)
			{
				_outputHub?.TriggerWhiteFlash();
			}
			UpdateFlowRail();
			if (status != null)
			{
				SetStatus(status);
			}
		}
		finally
		{
			_applyingLiveControl = false;
		}
	}

	private void UpdateFlowRail()
	{
		if (_lootMode)
		{
			// 摸金模式用右栏自己的三状态栏，普通九状态轨道与占位内容都不参与。
			return;
		}
		if (FlowRail == null)
		{
			return;
		}
		LiveControlState liveControl = _project.LiveControl;
		string text;
		switch (liveControl.Segment)
		{
		case LiveSegment.Opening:
		case LiveSegment.Waiting:
			text = "赛前准备";
			break;
		case LiveSegment.BanPick:
			text = ((liveControl.CurrentStep?.Name == "地图 BP") ? "地图BP" : "角色BP");
			break;
		case LiveSegment.InGame:
			text = liveControl.CurrentStep?.Name switch
			{
				"选点" => "展示选点", 
				"转场" => "转场", 
				"转场视频" => "转场视频", 
				"队伍一二得分" => "游戏画面", 
				_ => "展示选点", 
			};
			break;
		case LiveSegment.PostGame:
			text = ((liveControl.CurrentStep?.Name == "BO 比分") ? "BO比分" : "赛后数据");
			break;
		default:
			text = "赛前准备";
			break;
		}
		string current = text;
		if (_newFlowWaiting && !string.IsNullOrWhiteSpace(_newFlowWaitLabel))
		{
			// 等待只临时切直播控件到开场倒计时；中央录入区仍停在触发等待时的状态。
			current = _newFlowWaitLabel;
		}
		string text2 = $"{_project.Schedule.ActiveBoNumber}:{_project.Schedule.ActiveHalf}";
		bool flag = !string.Equals(text2, _flowRailHalfKey, StringComparison.Ordinal);
		_flowRailHalfKey = text2;
		MatchHalf? activeHalf = _project.Schedule.ActiveHalf;
		string[] array;
		if (activeHalf.HasValue && activeHalf != MatchHalf.Lower)
		{
			array = FlowRailSteps;
		}
		else
		{
			string[] flowRailSteps = FlowRailSteps;
			int num = 0;
			string[] array2 = new string[1 + flowRailSteps.Length];
			ReadOnlySpan<string> readOnlySpan = new ReadOnlySpan<string>(flowRailSteps);
			readOnlySpan.CopyTo(new Span<string>(array2).Slice(num, readOnlySpan.Length));
			num += readOnlySpan.Length;
			array2[num] = "BO比分";
			array = array2;
		}
		string[] steps = array;
		FlowRail.SetState(steps, current, !flag);
		FlowRail.Visibility = Visibility.Collapsed;
		if (_newFlowLayout)
		{
			FlowEditStepCombo.Visibility = Visibility.Collapsed;
			FlowEditAllButton.Visibility = Visibility.Collapsed;
			FlowNextHalfButton.Visibility = Visibility.Collapsed;
		}
		NewFlowRail.SetState(steps, current, !flag);
		_lastFlowStepTitle = current;
		FlowStepDefinition flowStepDefinition = FlowStepCatalog.All.FirstOrDefault((FlowStepDefinition s) => s.Title == current);
		if (flowStepDefinition != null)
		{
			NewFlowControl.SetFlowState(flowStepDefinition.Kind, null, !flag);
			FlowStepKind kind = flowStepDefinition.Kind;
			if ((uint)(kind - 4) <= 1u || (uint)(kind - 7) <= 1u)
			{
				NewFlowControl.ShowPlaceholder(flowStepDefinition.Title + "\n\n" + flowStepDefinition.DataPackage);
			}
			else
			{
				NewFlowControl.ShowBody();
				SyncStateCard(flowStepDefinition.Kind);
				FlowStepKind deferredKind = flowStepDefinition.Kind;
				Dispatcher.BeginInvoke((Action)(() =>
				{
					SyncStateCard(deferredKind);
				}), DispatcherPriority.Background);
				bool num2 = !App.AutomationMode || Environment.GetEnvironmentVariable("AID_FLOW_PRODUCT") == "1";
				StackPanel scheduleFrozenHost = ScheduleFrozenHost;
				bool flag2 = num2;
				if (!flag2)
				{
					kind = flowStepDefinition.Kind;
					flag2 = ((kind == FlowStepKind.MapBp || kind == FlowStepKind.Gameplay) ? true : false);
				}
				scheduleFrozenHost.Visibility = (flag2 ? Visibility.Collapsed : Visibility.Visible);
			}
		}
		RefreshFlowEditSteps();
		UpdateNewFlowChrome();
		if (!App.AutomationMode || Environment.GetEnvironmentVariable("AID_FLOW_PRODUCT") == "1")
		{
			ScheduleFlowHeaderRow.Visibility = Visibility.Collapsed;
		}
	}

	private void ApplyStateFooter(FlowStepKind kind)
	{
		if (_schedulePanel == null || _schedulePanel.Cards.Count == 0) return;

		// 先恢复所有卡片按钮，防止切状态后上一状态的「第一个/最后一个」隐藏态残留。
		bool hideForPreMatch = kind == FlowStepKind.PreMatch;
		foreach (ScheduleCard card in _schedulePanel.Cards)
		{
			card.ForwardButton.Visibility = hideForPreMatch ? Visibility.Collapsed : Visibility.Visible;
			card.BackButton.Visibility = Visibility.Visible;
			card.NextHintForProbe.Visibility = hideForPreMatch
				? Visibility.Collapsed
				: (card.NextHintForProbe.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed);
		}

		IReadOnlyList<int> indices = _schedulePanel.StateCardIndices(kind);
		if (indices.Count == 0) return;

		// 状态的第一张：不显示卡片自带的「上一步」；返回上一状态走右栏总控。
		ScheduleCard first = _schedulePanel.Cards[indices[0]];
		first.BackButton.Visibility = Visibility.Collapsed;

		// 状态的最后一张：不再显示「确认/下一场」；完成本状态后由右栏「下一状态」推进。
		ScheduleCard last = _schedulePanel.Cards[indices[indices.Count - 1]];
		last.ForwardButton.Visibility = Visibility.Collapsed;
		last.SetNextHint("本状态已填写完成");
	}

	private void SyncStateCard(FlowStepKind kind)
	{
		if (_syncingStateCard || _schedulePanel == null || _lootMode)
		{
			return;
		}
		// 音频提示位跟随真正显示的状态，而不是流程循环的默认 First 状态。
		_audioFlowPlayer?.ApplyFlow(kind, CurrentBoNumber());
		if (!App.AutomationMode)
		{
			InMatchColumnHost.Visibility = Visibility.Visible;
			// MainWindowState 仍可能是 PreMatch，但新右栏已经把赛程卡显示出来了；
			// 不把命中测试打开，用户会觉得整个功能区完全点不了。
			InMatchColumnHost.IsHitTestVisible = true;
		}
		if (kind == FlowStepKind.PreMatch && _schedulePanel.CurrentRecord is { } prematchRecord && _project != null)
		{
			NewFlowControl.ShowPreMatchSetup(prematchRecord, _project.PreMatch);
			NewFlowControl.ShowAudioBoSelectors(BuildAudioBoChoices(prematchRecord.BoNumber));
			if (prematchRecord.BoNumber > 1)
			{
				// BO2+ 的赛前准备只问人员轮换。
				NewFlowControl.ShowRotationEditor(prematchRecord, _project.PreMatch);
				return;
			}
			// BO1：继续走下面的开场倒计时卡。
		}
		int num = -1;
		for (int i = 0; i < _schedulePanel.Cards.Count; i++)
		{
			string title = _schedulePanel.Cards[i].Title;
			bool flag = kind switch
			{
				FlowStepKind.PreMatch => title == "开场倒计时", 
				FlowStepKind.MapBp => (title == "禁用地图" || title == "选择地图") ? true : false, 
				FlowStepKind.RoleBp => IsRole(title), 
				FlowStepKind.Selection => IsSelection(title), 
				FlowStepKind.Gameplay => title == "得分录入", 
				_ => false, 
			};
			if (((!flag || kind != FlowStepKind.MapBp || !(title == "禁用地图") || !_schedulePanel.Cards[i].IsComplete) && (!flag || kind != FlowStepKind.RoleBp || !title.Contains("本局BP设置", StringComparison.Ordinal) || !_schedulePanel.Cards[i].IsComplete) && (!flag || kind != FlowStepKind.Selection || !(title == "求生角色分配") || !_schedulePanel.Cards[i].IsComplete)) & flag)
			{
				num = i;
				break;
			}
		}
		if (num < 0)
		{
			ApplyStateFooter(kind);
			return;
		}
		_schedulePanel.SingleCardMode = true;
		if (num == _schedulePanel.CurrentCardIndex)
		{
			_schedulePanel.ApplySingleCardVisibility();
			ApplyStateFooter(kind);
			return;
		}
		_syncingStateCard = true;
		try
		{
			_schedulePanel.ExitEditAllCards();
			_schedulePanel.SingleCardMode = true;
			_schedulePanel.GoToCard(num);
			_schedulePanel.ApplySingleCardVisibility();
			ApplyStateFooter(kind);
			Dispatcher.BeginInvoke(new Action(() => _schedulePanel?.ScrollToConfirm()), DispatcherPriority.Background);
		}
		finally
		{
			_syncingStateCard = false;
		}
		static bool IsRole(string t)
		{
			if (!t.Contains("本局BP设置", StringComparison.Ordinal) && !t.StartsWith("禁用求生者", StringComparison.Ordinal) && !t.StartsWith("选择求生者", StringComparison.Ordinal) && !t.StartsWith("禁用监管者", StringComparison.Ordinal))
			{
				return t.StartsWith("选择监管者", StringComparison.Ordinal);
			}
			return true;
		}
		static bool IsSelection(string t)
		{
			if (!(t == "求生角色分配") && !t.StartsWith("求生天赋", StringComparison.Ordinal))
			{
				return t.StartsWith("监管天赋", StringComparison.Ordinal);
			}
			return true;
		}
	}

	private void RefreshFlowEditSteps()
	{
		if (FlowEditStepCombo == null)
		{
			return;
		}
		IReadOnlyList<string> readOnlyList = _schedulePanel?.CardTitlesForProbe ?? Array.Empty<string>();
		int value = _schedulePanel?.CurrentCardIndexForProbe ?? 0;
		bool flag = FlowEditStepCombo.Items.Count == readOnlyList.Count;
		if (flag)
		{
			for (int i = 0; i < readOnlyList.Count; i++)
			{
				if (!string.Equals(FlowEditStepCombo.Items[i] as string, readOnlyList[i], StringComparison.Ordinal))
				{
					flag = false;
					break;
				}
			}
		}
		_updatingFlowEditSteps = true;
		try
		{
			if (!flag)
			{
				FlowEditStepCombo.Items.Clear();
				foreach (string item in readOnlyList)
				{
					FlowEditStepCombo.Items.Add(item);
				}
			}
			if (readOnlyList.Count > 0)
			{
				FlowEditStepCombo.SelectedIndex = Math.Clamp(value, 0, readOnlyList.Count - 1);
			}
		}
		finally
		{
			_updatingFlowEditSteps = false;
		}
	}

	private void OnFlowEditAllClick(object sender, RoutedEventArgs e)
	{
		if (_schedulePanel != null)
		{
			_flowEditingAll = !_flowEditingAll;
			if (_flowEditingAll)
			{
				_schedulePanel.EditAllCards();
				FlowEditAllButton.Content = "返回流程";
				FlowEditStepCombo.IsEnabled = false;
				SetStatus("编辑全部：当前半场全部卡片已展开，修改直接写入数据；不会推进播出");
			}
			else
			{
				_schedulePanel.ExitEditAllCards();
				FlowEditAllButton.Content = "编辑全部";
				FlowEditStepCombo.IsEnabled = true;
				SetStatus("已返回流程视图");
			}
			UpdateFlowRail();
		}
	}

	private void OnFlowNextHalfClick(object sender, RoutedEventArgs e)
	{
		if (_schedulePanel != null)
		{
			bool flag = _schedulePanel.AdvanceHalfManually();
			SetStatus(flag ? "已手动进入下一半场" : "已经是最后一个半场");
			UpdateFlowRail();
		}
	}

	private void OnFlowEditStepChanged(object sender, SelectionChangedEventArgs e)
	{
		if (!_updatingFlowEditSteps && _schedulePanel != null)
		{
			int selectedIndex = FlowEditStepCombo.SelectedIndex;
			if (selectedIndex >= 0 && selectedIndex < _schedulePanel.CardTitlesForProbe.Count && selectedIndex != _schedulePanel.CurrentCardIndexForProbe)
			{
				_schedulePanel.GoToCard(selectedIndex);
				UpdateFlowRail();
				SetStatus($"编辑步骤：{FlowEditStepCombo.SelectedItem}（只切换录入卡，未切播出）");
			}
		}
	}

	private void UpdateLiveStatusText()
	{
		if (OverlayPhaseStatusText != null)
		{
			LiveControlState liveControl = _project.LiveControl;
			string text = (liveControl.EmergencyPaused ? "技术暂停中" : (liveControl.CurrentStep?.Name ?? "无控件（只有流）"));
			OverlayPhaseStatusText.Text = "控件：" + text + " · " + liveControl.SegmentLabel;
		}
	}

	private void RefreshLiveScene()
	{
		SceneItem[] snapshot = BuildVisibleLiveSceneSnapshot(out bool boundToMissingSource);
		_liveSceneItems = snapshot.Length;
		_liveSceneIds = snapshot.Select(item => item.SourceId).ToArray();
		_outputHub?.UpdateScene(snapshot.Length == 0 ? null : snapshot);
		_ = boundToMissingSource;
	}

	/// <summary>
	/// 当前真正会进入输出的一批视频项：可见性 + 当前流绑定都过滤掉。
	/// 预览、推流、录制、命中测试必须共用这一份快照。
	/// </summary>
	private SceneItem[] BuildVisibleLiveSceneSnapshot(out bool boundToMissingSource)
	{
		boundToMissingSource = false;
		DirectorScene? currentScene = _project?.CurrentScene;
		if (currentScene == null) return Array.Empty<SceneItem>();

		LiveControlState liveControl = _project.LiveControl;
		if (liveControl.CurrentStreamRole == LiveStreamRole.None)
			return Array.Empty<SceneItem>();

		string text = liveControl.StreamIdFor(liveControl.CurrentStreamRole);
		if (!string.IsNullOrWhiteSpace(text) && Guid.TryParse(text, out Guid id))
		{
			SceneItem? sceneItem = currentScene.Items.FirstOrDefault(candidate => candidate.SourceId == id);
			if (sceneItem != null)
			{
				// 绑定的流被从场景里隐藏后，输出就是空的；不能退回“整个场景”。
				return sceneItem.Visible ? new[] { sceneItem } : Array.Empty<SceneItem>();
			}
			boundToMissingSource = true;
		}

		return currentScene.Items.Where(item => item.Visible).ToArray();
	}

	internal void OnVideoSourceVisibilityChanged()
	{
		SceneItem[] snapshot = BuildVisibleLiveSceneSnapshot(out _);
		if (_selectedItem != null && !snapshot.Contains(_selectedItem))
		{
			ClearSelection();
		}
		RefreshLiveScene();
		UpdatePreviewOverlay();
		UpdatePreviewHint();
	}

	private void OnHalfSettlementCompleted()
	{
		HalfSettledCountForProbe++;
		_holdLiveSegmentAfterSettle = true;
		int? activeBoNumber = _project.Schedule.ActiveBoNumber;
		if (activeBoNumber.HasValue)
		{
			int valueOrDefault = activeBoNumber.GetValueOrDefault();
			MatchHalf? activeHalf = _project.Schedule.ActiveHalf;
			if (activeHalf.HasValue)
			{
				MatchHalf valueOrDefault2 = activeHalf.GetValueOrDefault();
				_project.Schedule.Find(valueOrDefault, valueOrDefault2)?.Settle();
			}
		}
		_project.Schedule.RebuildGlobalBans(_project.Rules, _project.Pools);
		if (string.Equals(_lastFlowStepTitle, "游戏画面", StringComparison.Ordinal))
		{
			SetStatus("比分已预输入：进入「赛后数据」才提交上屏；数据已就绪，等导播手动切入");
			UpdateFlowRail();
		}
		else
		{
			// 只更新数据就绪状态；不自动切换直播段 / 控件（由导播手动切入）。
			SetStatus("控件：本半场已确认 · 数据已就绪，等导播手动切入下一阶段");
			UpdateFlowRail();
			RefreshOverlayForProbe();
		}
	}

	internal void NotifyHalfSettlementForProbe()
	{
		OnHalfSettlementCompleted();
	}

	internal double OverlayLiveAlphaForProbe(string? layerId)
	{
		return _overlayRenderer?.LiveAlphaForProbe(layerId) ?? (-1.0);
	}

	internal void SetLiveCountdownRemainingForProbe(int seconds)
	{
		_project.LiveControl.CountdownRemainingSeconds = Math.Max(0, seconds);
	}

	internal void TickLiveCountdownForProbe()
	{
		TickLiveCountdown();
	}

	internal void StartOpeningFadeForProbe()
	{
		StartOpeningFadeOut();
	}

	internal void SimulateOpeningFadeElapsedForProbe(double milliseconds)
	{
		if (_openingFadeTimer == null)
		{
			StartOpeningFadeOut();
		}
		_openingFadeStartTicks = Stopwatch.GetTimestamp() - (long)(Math.Max(0.0, milliseconds) / 1000.0 * (double)Stopwatch.Frequency);
		OnOpeningFadeTick(null, EventArgs.Empty);
	}

	internal void LiveJumpTo(LiveSegment segment, int stepIndex)
	{
		_holdLiveSegmentAfterSettle = false;
		Live.JumpTo(segment, stepIndex);
		ApplyLiveControl($"控件：已跳转到「{Live.CurrentStreamRole.Label()} / {Live.CurrentStep?.Name ?? "（无控件：只有流）"}」");
	}

	internal void LiveGoNext()
	{
		_holdLiveSegmentAfterSettle = false;
		LiveControlState liveControl = _project.LiveControl;
		if (liveControl.EmergencyPaused)
		{
			SetStatus("流与控件控制：技术暂停中，先「恢复」再切控件");
			return;
		}
		bool flag = liveControl.AdvanceStep() || liveControl.AdvanceSegment();
		ApplyLiveControl(flag ? ("流与控件控制：" + liveControl.SegmentLabel + " → " + (liveControl.CurrentStep?.Name ?? "（无控件）")) : "流与控件控制：已经是最后一个控件");
	}

	internal void LiveGoBack()
	{
		LiveControlState liveControl = _project.LiveControl;
		if (liveControl.EmergencyPaused)
		{
			SetStatus("流与控件控制：技术暂停中，先「恢复」再切控件");
			return;
		}
		if (!liveControl.RetreatStep())
		{
			LiveSegment[] order = LiveFlow.Order;
			if (order != null && order.Length > 1)
			{
				int num = Array.IndexOf(order, liveControl.Segment);
				if (num > 0)
				{
					liveControl.EnterSegment(order[num - 1]);
					liveControl.StepIndex = Math.Max(0, liveControl.Steps.Count - 1);
				}
			}
		}
		ApplyLiveControl("流与控件控制：" + liveControl.SegmentLabel + " → " + (liveControl.CurrentStep?.Name ?? "（无控件）"));
	}

	internal void LiveToggleAuto()
	{
		LiveControlState liveControl = _project.LiveControl;
		liveControl.Auto = !liveControl.Auto;
		ApplyLiveControl(liveControl.Auto ? "流与控件控制：自动（BP / 游戏内 / 赛后 跟随赛程）" : "流与控件控制：手动（只按「下一个」推进）");
	}

	internal void LiveToggleEmergency()
	{
		LiveControlState liveControl = _project.LiveControl;
		if (liveControl.EmergencyPaused)
		{
			liveControl.ResumeFromEmergency();
			ApplyLiveControl("流与控件控制：已恢复");
		}
		else
		{
			liveControl.EmergencyStop();
			ApplyLiveControl("流与控件控制：紧急终止（技术暂停中 → 背景流）");
		}
	}

	internal void OpenLiveStreamDialog()
	{
		LiveStreamDialog liveStreamDialog = new LiveStreamDialog(_project.Sources, _project.LiveControl, _project.AudioFlow)
		{
			Owner = this
		};
		if (liveStreamDialog.ShowDialog() == true)
		{
			liveStreamDialog.ApplyTo(_project.LiveControl);
			liveStreamDialog.ApplyAudioTo(_project.AudioFlow);
			ApplyLiveControl("流与控件控制：已更新流绑定");
			_audioFlowPlayer?.Refresh(_flowLoop.Current, CurrentBoNumber());
			if (_schedulePanel?.CurrentRecord is { } record)
				NewFlowControl.ShowAudioBoSelectors(BuildAudioBoChoices(record.BoNumber));
		}
	}

	private void TickLiveCountdown()
	{
		LiveControlState liveControl = _project.LiveControl;
		if (liveControl.Segment != LiveSegment.Opening || liveControl.EmergencyPaused)
		{
			return;
		}
		if (liveControl.CountdownRemainingSeconds > 0)
		{
			_applyingLiveControl = true;
			try
			{
				liveControl.CountdownRemainingSeconds--;
				_project.Overlay.LiveCountdownText = DirectorProject.FormatCountdown(liveControl.CountdownRemainingSeconds);
			}
			finally
			{
				_applyingLiveControl = false;
			}
			if (liveControl.CountdownRemainingSeconds == 0)
			{
				StartOpeningFadeOut();
			}
			else
			{
				RefreshOverlayForProbe();
			}
		}
		else if (liveControl.Auto && _project.OpeningCountdownSeconds == 0 && !_openingFadeCompleted)
		{
			liveControl.EnterSegment(LiveSegment.Waiting);
			ApplyLiveControl("开场（不倒计时）→ 等待（只有背景流）");
		}
	}

	private void StartOpeningFadeOut()
	{
		if (_openingFadeTimer == null)
		{
			_openingFadeCompleted = false;
			_project.Overlay.LiveSyntheticFade = 1.0;
			_openingFadeStartTicks = Stopwatch.GetTimestamp();
			_openingFadeTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
			{
				Interval = TimeSpan.FromMilliseconds(16.666666666666668)
			};
			_openingFadeTimer.Tick += OnOpeningFadeTick;
			_openingFadeTimer.Start();
			OnOpeningFadeTick(null, EventArgs.Empty);
		}
	}

	private void OnOpeningFadeTick(object? sender, EventArgs e)
	{
		double num = Math.Clamp((double)(Stopwatch.GetTimestamp() - _openingFadeStartTicks) * 1000.0 / (double)Stopwatch.Frequency / 500.0, 0.0, 1.0);
		_project.Overlay.LiveSyntheticFade = 1.0 - num;
		RefreshOverlayForProbe();
		if (!(num < 1.0))
		{
			StopOpeningFade();
			_openingFadeCompleted = true;
			LiveControlState liveControl = _project.LiveControl;
			if (liveControl.Auto && liveControl.Segment == LiveSegment.Opening)
			{
				liveControl.EnterSegment(LiveSegment.Waiting);
				ApplyLiveControl("开场倒计时结束 → 等待（只有背景流）");
			}
			else
			{
				ApplyLiveControl("控件：开场倒计时已结束（手动模式，保持隐藏）");
			}
		}
	}

	private void StopOpeningFade()
	{
		if (_openingFadeTimer != null)
		{
			_openingFadeTimer.Stop();
			_openingFadeTimer.Tick -= OnOpeningFadeTick;
			_openingFadeTimer = null;
		}
	}

	private void SyncLiveSegmentWithPhase()
	{
		LiveControlState liveControl = _project.LiveControl;
		if (_holdLiveSegmentAfterSettle) return;
		if (!liveControl.Auto || liveControl.EmergencyPaused || _applyingLiveControl || (uint)liveControl.Segment <= 1u)
		{
			return;
		}
		LiveSegment? liveSegment;
		switch (_overlaySnapshot?.Current.Phase ?? OverlayPhase.Idle)
		{
		case OverlayPhase.BanPick:
			liveSegment = LiveSegment.BanPick;
			break;
		case OverlayPhase.InMatch:
		case OverlayPhase.Intermission:
			liveSegment = LiveSegment.InGame;
			break;
		case OverlayPhase.Result:
			liveSegment = LiveSegment.PostGame;
			break;
		default:
			liveSegment = null;
			break;
		}
		LiveSegment? liveSegment2 = liveSegment;
		if (liveSegment2.HasValue)
		{
			LiveSegment valueOrDefault = liveSegment2.GetValueOrDefault();
			if (valueOrDefault != liveControl.Segment)
			{
				liveControl.EnterSegment(valueOrDefault);
				ApplyLiveControl("流与控件控制：赛程推进 → " + liveControl.SegmentLabel);
			}
		}
	}

	internal void SetOpeningPanelForProbe(int x, int y, int width, int height)
	{
		OverlayLayer overlayLayer = _project.Overlay.For(OverlayLayerKind.OpeningPanel);
		if (overlayLayer != null)
		{
			overlayLayer.Transform = new SourceTransform(x, y, width, height);
			RefreshOverlayForProbe();
		}
	}

	internal void SetOverlayManualPhaseForProbe(bool manualMode, OverlayPhase phase)
	{
		_project.Overlay.LiveDriven = false;
		_project.Overlay.ManualPhase = phase;
		_project.Overlay.ManualMode = manualMode;
		UpdateOverlayModeUi();
		RefreshOverlayForProbe();
	}

	internal void OpenOverlayPhaseMenuForProbe()
	{
		BuildOverlayPhaseMenu();
		if (OverlayPhaseMenu != null)
		{
			OverlayPhaseMenu.Visibility = Visibility.Visible;
		}
	}

	internal void RefreshOverlayModeUiForProbe()
	{
		UpdateOverlayModeUi();
	}

	internal bool ClickOverlayPhaseMenuItemForProbe(OverlayPhase phase)
	{
		BuildOverlayPhaseMenu();
		Button button = OverlayPhaseMenuItems.Children.OfType<Button>().FirstOrDefault((Button button2) => button2.Tag is OverlayPhase overlayPhase && overlayPhase == phase);
		if (button == null)
		{
			return false;
		}
		button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		return true;
	}

	internal bool AdvanceOverlayTransitionForProbe(double deltaMilliseconds)
	{
		if (_overlayRenderer == null)
		{
			return false;
		}
		bool result = _overlayRenderer.AdvanceTransition(deltaMilliseconds);
		RefreshOverlayFrame();
		return result;
	}

	private static void CollectButtonTexts(DependencyObject root, List<string> texts)
	{
		ContentControl contentControl;
		if (!(root is Button button))
		{
			if (root is Panel panel)
			{
				{
					foreach (UIElement child2 in panel.Children)
					{
						CollectButtonTexts(child2, texts);
					}
					return;
				}
			}
			if (root is Border { Child: var child })
			{
				if (child != null)
				{
					CollectButtonTexts(child, texts);
				}
				return;
			}
			contentControl = root as ContentControl;
			if (contentControl == null)
			{
				return;
			}
		}
		else
		{
			if (button.Content is string item)
			{
				texts.Add(item);
				return;
			}
			contentControl = (ContentControl)root;
		}
		if (contentControl.Content is DependencyObject root2)
		{
			CollectButtonTexts(root2, texts);
		}
	}

	internal OverlayLayer? AddCustomOverlayLayerForProbe(string sourcePath)
	{
		return AddCustomOverlayLayerFromFile(sourcePath);
	}

	internal bool ApplyOverlayImageForProbe(OverlayLayer layer, string sourcePath)
	{
		return ApplyOverlayImageToLayer(layer, sourcePath);
	}

	internal bool ResetOverlayImageForProbe(OverlayLayer layer)
	{
		return ResetOverlayImage(layer);
	}

	internal void RefreshPreviewForProbe()
	{
		RebuildPreview();
	}

	internal void RefreshProjectViewForProbe()
	{
		UpdateProjectView();
	}

	internal void SelectSceneItemForProbe(SceneItem? item)
	{
		_selectedItem = item;
		UpdatePreviewOverlay();
	}

	internal void RefreshSchedulePanelForProbe()
	{
		_schedulePanel?.Refresh();
	}

	internal bool SwapCurrentHalfSidesForProbe()
	{
		return (_schedulePanel?.CurrentRecord)?.AutoSwapSides() ?? false;
	}

	internal TeamCard? TeamCardForProbe(int index)
	{
		return _teamCards.ElementAtOrDefault(index);
	}

	internal void SwitchMatchStateForProbe(MainWindowState target, bool animate)
	{
		SwitchMatchState(target, animate);
	}

	internal bool EnterInMatchForProbe(bool animate = false)
	{
		return ConfirmPreMatch(animate);
	}

	internal bool BackToPreMatchForProbe(bool animate = false)
	{
		return BackToPreMatch(animate);
	}

	internal void SetBackConfirmationForProbe(Func<string, bool> handler)
	{
		ConfirmClearScheduleHandler = handler;
		ConfirmClearScheduleCalls = 0;
	}

	internal void ResetPreMatchForProbe()
	{
		for (int i = 0; i < _project.PreMatch.Teams.Count; i++)
		{
			PreMatchTeam preMatchTeam = _project.PreMatch.Teams[i];
			preMatchTeam.Name = string.Empty;
			preMatchTeam.ThemeColor = PreMatchTeam.DefaultThemeColors[Math.Clamp(i, 0, 1)];
			preMatchTeam.ImageUri = null;
			preMatchTeam.ResetRoster();
		}
		_project.PreMatch.BestOf = 3;
		_project.PreMatch.MapPickTeamIndex = 0;
		_project.Rules.ApplyMapPickTeam(MatchActor.Home);
		_project.Schedule.Clear();
		_schedulePanel?.ResetForWithdraw();
		ResetMatchProgressText();
		_preMatchMasked = false;
		SwitchMatchState(MainWindowState.PreMatch, animate: false);
		RebuildPreMatchPanel();
		SetStatus("赛前信息已重置（探针用）。");
	}

	internal void ScrollScheduleToBottom()
	{
		ScheduleScroll.UpdateLayout();
		ScheduleScroll.ScrollToEnd();
	}

	internal void ScrollScheduleToTop()
	{
		ScheduleScroll.UpdateLayout();
		ScheduleScroll.ScrollToTop();
	}

	internal void ScrollScheduleToOffset(double offset)
	{
		ScheduleScroll.UpdateLayout();
		ScheduleScroll.ScrollToVerticalOffset(Math.Max(0.0, offset));
	}

	public void SetCurrentState(string text)
	{
		if (!string.IsNullOrEmpty(text))
		{
			CurrentStateText.Text = text;
			if (text.StartsWith("当前填写 ", StringComparison.Ordinal))
			{
				_halfStateText = text.Substring("当前填写 ".Length);
			}
			RefreshMatchupText();
		}
	}

	private void OnPreMatchCardChanged()
	{
		RefreshMatchupText();
		_project.Schedule.SyncFromPreMatch(_project.PreMatch);
		RefreshSchedulePanel();
		UpdatePreMatchConfirmState();
	}

	public bool ExportScheduleJson(string? target = null)
	{
		if (target == null)
		{
			target = AskSchedulePath("导出赛程", ScheduleFileName(".json"), "赛程 JSON (*.json)|*.json|所有文件 (*.*)|*.*", ".json");
		}
		if (target == null)
		{
			SetStatus("已取消导出赛程");
			return false;
		}
		_project.Schedule.SyncFromPreMatch(_project.PreMatch);
		_project.Schedule.SyncHunterAssignments();
		if (MatchScheduleJson.Save(_project.Schedule, target, out string error))
		{
			SetStatus("赛程已导出：" + target + DescribeScheduleIssues());
			MigrationHelper.RevealInExplorer(target);
			return true;
		}
		SetStatus(error ?? ("导出赛程失败：" + target));
		return false;
	}

	public bool ExportScheduleExcel(string? target = null)
	{
		if (target == null)
		{
			target = AskSchedulePath("导出赛程 Excel", ScheduleFileName(".xlsx"), "Excel 工作簿 (*.xlsx)|*.xlsx|所有文件 (*.*)|*.*", ".xlsx");
		}
		if (target == null)
		{
			SetStatus("已取消导出赛程 Excel");
			return false;
		}
		_project.Schedule.SyncFromPreMatch(_project.PreMatch);
		_project.Schedule.SyncHunterAssignments();
		if (MatchScheduleExcel.Export(_project.Schedule, target, out string error))
		{
			SetStatus("赛程 Excel 已导出：" + target + DescribeScheduleIssues());
			MigrationHelper.RevealInExplorer(target);
			return true;
		}
		SetStatus(error ?? ("导出赛程 Excel 失败：" + target));
		return false;
	}

	private string DescribeScheduleIssues()
	{
		List<string> list = _project.Schedule.Validate(_project.PreMatch);
		if (list.Count != 0)
		{
			return $"（有 {list.Count} 项待修正：{list[0]}）";
		}
		return string.Empty;
	}

	internal string ScheduleFileName(string extension)
	{
		string text = _project.PreMatch.Team1.Name.Trim();
		string text2 = _project.PreMatch.Team2.Name.Trim();
		if (text.Length == 0)
		{
			text = "队伍1";
		}
		if (text2.Length == 0)
		{
			text2 = "队伍2";
		}
		string text3 = $"{text} vs {text2} {DateTime.Now:yyyy-MM-dd} 赛程{extension}";
		char[] invalidFileNameChars = System.IO.Path.GetInvalidFileNameChars();
		foreach (char oldChar in invalidFileNameChars)
		{
			text3 = text3.Replace(oldChar, '_');
		}
		return text3;
	}

	private string? AskSchedulePath(string title, string fileName, string filter, string defaultExt)
	{
		try
		{
			SaveFileDialog saveFileDialog = new SaveFileDialog
			{
				Title = title,
				FileName = fileName,
				DefaultExt = defaultExt,
				Filter = filter,
				InitialDirectory = AppPaths.ScheduleDirectory
			};
			if (saveFileDialog.ShowDialog(this) == true)
			{
				return saveFileDialog.FileName;
			}
			return null;
		}
		catch
		{
			string text = System.IO.Path.Combine(AppPaths.ScheduleDirectory, fileName);
			SetStatus("保存对话框打不开，已改用默认落点：" + text);
			return text;
		}
	}

	private void RefreshMatchupText()
	{
		if (_project?.PreMatch == null)
		{
			return;
		}
		if (_lootMode)
		{
			CurrentMatchText.Text = string.Empty;
			return;
		}
		string text = _project.PreMatch.Team1.Name;
		string text2 = _project.PreMatch.Team2.Name;
		if (string.IsNullOrWhiteSpace(text))
		{
			text = "XXX";
		}
		if (string.IsNullOrWhiteSpace(text2))
		{
			text2 = "XXX";
		}
		CurrentMatchText.Text = $"{text.Trim()} vs {text2.Trim()}\u3000{_halfStateText}";
		if (RightOnlyMatchText != null) RightOnlyMatchText.Text = CurrentMatchText.Text;
	}

	public void RebuildPreMatchPanel()
	{
		RefreshMatchupText();
		RebuildBestOfSelector();
		PreMatchTeamsPanel.Children.Clear();
		_teamCards.Clear();
		int num = 0;
		foreach (PreMatchTeam team in _project.PreMatch.Teams)
		{
			TeamCard teamCard = new TeamCard(team, _project.PreMatch, SetStatus, ImportTeamFromFile, (PreMatchTeam t) =>
			{
				ExportTeamTemplate(t);
			});
			teamCard.Margin = new Thickness((num != 0) ? 4 : 0, 0.0, (num == 0) ? 4 : 0, 8.0);
			Grid.SetColumn(teamCard, num % 2);
			teamCard.Changed += OnPreMatchCardChanged;
			_teamCards.Add(teamCard);
			PreMatchTeamsPanel.Children.Add(teamCard);
			num++;
		}
		UpdatePreMatchConfirmState();
	}

	public void RefreshPreMatchCards()
	{
		RefreshMatchupText();
		PaintBestOfSelector();
		foreach (TeamCard teamCard in _teamCards)
		{
			teamCard.Refresh();
		}
		_project.Schedule.SyncFromPreMatch(_project.PreMatch);
		RefreshSchedulePanel();
		UpdatePreMatchConfirmState();
	}

	public bool ValidatePreMatch(bool announceSuccess = true)
	{
		RefreshMatchupText();
		List<string> list = _project.PreMatch.ValidateRoster();
		if (list.Count == 0)
		{
			if (announceSuccess)
			{
				SetStatus("赛前信息校验通过：两队名单填完、队名与主题色都不冲突。");
			}
			return true;
		}
		string text = string.Join("；", list.Take(4));
		if (list.Count > 4)
		{
			text += $"；…共 {list.Count} 项";
		}
		SetStatus("赛前信息校验未通过：" + text);
		return false;
	}

	private void RebuildBestOfSelector()
	{
		BestOfPanel.Children.Clear();
		_bestOfButtons.Clear();
		int[] legalBestOfValues = PreMatchInfo.LegalBestOfValues;
		for (int i = 0; i < legalBestOfValues.Length; i++)
		{
			int value = legalBestOfValues[i];
			Button button = new Button
			{
				Content = $"BO{value}",
				Tag = value,
				Margin = new Thickness(0.0, 0.0, (i != legalBestOfValues.Length - 1) ? 4 : 0, 0.0)
			};
			Style style = ThemeResource<Style>("EdBoButton");
			if (style != null)
			{
				button.Style = style;
			}
			button.Click += (object _, RoutedEventArgs _) =>
			{
				SetBestOf(value);
			};
			_bestOfButtons.Add(button);
			BestOfPanel.Children.Add(button);
		}
		PaintBestOfSelector();
	}

	private void PaintBestOfSelector()
	{
		int num = _project?.PreMatch?.BestOf ?? 3;
		Brush brush = ThemeResource<Brush>("EdAccentDim") ?? Brushes.SteelBlue;
		Brush brush2 = ThemeResource<Brush>("EdAccent") ?? Brushes.SteelBlue;
		Brush brush3 = ThemeResource<Brush>("EdPanelAlt") ?? Brushes.DimGray;
		Brush brush4 = ThemeResource<Brush>("EdBorder") ?? Brushes.Gray;
		Brush brush5 = ThemeResource<Brush>("EdText") ?? Brushes.White;
		foreach (Button bestOfButton in _bestOfButtons)
		{
			bool flag = bestOfButton.Tag is int num2 && num2 == num;
			bestOfButton.Background = (flag ? brush : brush3);
			bestOfButton.BorderBrush = (flag ? brush2 : brush4);
			bestOfButton.Foreground = (flag ? Brushes.White : brush5);
			bestOfButton.FontWeight = (flag ? FontWeights.SemiBold : FontWeights.Normal);
		}
	}

	private void SetBestOf(int value)
	{
		_project.PreMatch.BestOf = value;
		PaintBestOfSelector();
		SetStatus("赛前信息：赛制 = " + _project.PreMatch.BestOfText);
	}

	private int CurrentBoNumber()
		=> _schedulePanel?.CurrentRecord?.BoNumber ?? _flowLoop.BoNumber;

	/// <summary>赛前准备里需要显示的「每 BO 切换」音频下拉。</summary>
	private IReadOnlyList<AudioBoChoice> BuildAudioBoChoices(int boNumber)
	{
		var result = new List<AudioBoChoice>();
		foreach (AudioCueKind cue in new[] { AudioCueKind.Bp, AudioCueKind.Intermission })
		{
			AudioCueBinding binding = _project.AudioFlow[cue];
			if (!binding.AllowsMultiple || binding.SourceNames.Count <= 1 || !binding.IsPerBoMode) continue;
			string selected = binding.SourceForBo(boNumber) ?? binding.SourceNames[0];
			result.Add(new AudioBoChoice(cue, cue.Label(), binding.SourceNames.ToList(), selected));
		}
		return result;
	}

	private void SetBoMapPickTeam(int boNumber, int teamIndex)
	{
		PreMatchInfo preMatch = _project.PreMatch;
		preMatch.SetMapPickTeamForBo(boNumber, teamIndex);
		_project.Rules.ApplyMapPickTeamToBo(boNumber, MapBpOwnership.ActorForTeamIndex(teamIndex));
		if (_schedulePanel?.CurrentRecord is { } record)
			NewFlowControl.ShowPreMatchSetup(record, preMatch);
		UpdateNewFlowChrome();
		RefreshOverlayForProbe();
		SetStatus($"BO{boNumber} 地图选图方：{preMatch.TeamDisplayName(teamIndex)} 选图");
	}

	private void SetBoSurvivorTeam(int boNumber, int survivorTeamIndex)
	{
		PreMatchInfo preMatch = _project.PreMatch;
		preMatch.SetSurvivorTeamForBo(boNumber, survivorTeamIndex);
		_schedulePanel?.ApplyBoSettings(boNumber);
		if (_schedulePanel?.CurrentRecord is { } record)
			NewFlowControl.ShowPreMatchSetup(record, preMatch);
		UpdateNewFlowChrome();
		RefreshOverlayForProbe();
		SetStatus($"BO{boNumber} 选边：{preMatch.TeamDisplayName(survivorTeamIndex)} 求生 / " +
		          $"{preMatch.TeamDisplayName(1 - survivorTeamIndex)} 监管");
	}

	internal void SetMapPickTeam(int index)
	{
		PreMatchInfo preMatch = _project.PreMatch;
		int num = Math.Clamp(index, 0, 1);
		bool flag = preMatch.MapPickTeamIndex != num;
		string keepTitle = _schedulePanel?.CurrentCardTitleForProbe ?? string.Empty;
		preMatch.MapPickTeamIndex = num;
		int num2 = _project.Rules.ApplyMapPickTeam(preMatch.MapPickActor);
		if (!flag && num2 == 0)
		{
			SetStatus("赛程信息：" + preMatch.MapPickTeamText + "（规则里的选图步骤已经一致）");
			return;
		}
		RefreshSchedulePanel();
		// Refresh 会把卡片序列重建到第一张；换选图方的人必须还停在刚才那张地图卡上，
		// 不能跳回「开场倒计时」。
		if (_schedulePanel != null && keepTitle.Length > 0)
		{
			int keepIndex = _schedulePanel.Cards
				.Select((card, cardIndex) => (card, cardIndex))
				.FirstOrDefault(x => x.card.Title == keepTitle).cardIndex;
			if (keepTitle == "开场倒计时" || _schedulePanel.Cards.Count == 0)
				keepIndex = 0;
			keepIndex = Math.Clamp(keepIndex, 0, Math.Max(0, _schedulePanel.Cards.Count - 1));
			_schedulePanel.GoToCard(keepIndex);
			_schedulePanel.ApplySingleCardVisibility();
			Dispatcher.BeginInvoke(new Action(() => _schedulePanel?.ScrollToConfirm()), DispatcherPriority.Background);
		}
		SetStatus($"赛程信息：{preMatch.MapPickTeamText}（已同步 {num2} 个 BO 的选图步骤）");
	}

	private void OnPreMatchPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (!(e.PropertyName != "BestOf"))
		{
			RunOnUi(() =>
			{
				PaintBestOfSelector();
				RefreshSchedulePanel();
			});
		}
	}

	private void RunOnUi(Action action)
	{
		if (Dispatcher.CheckAccess())
		{
			action();
		}
		else
		{
			Dispatcher.BeginInvoke(action);
		}
	}

	internal static T? ThemeResource<T>(string key) where T : class
	{
		return Application.Current?.TryFindResource(key) as T;
	}

	private void OnImportPreMatchClick(object sender, RoutedEventArgs e)
	{
		ImportPreMatchFromExcel();
	}

	private void OnExportPreMatchTemplateClick(object sender, RoutedEventArgs e)
	{
		ExportPreMatchTemplate();
	}

	public string? ExportTeamTemplate(PreMatchTeam team)
	{
		try
		{
			string text = PreMatchExcel.ExportTeamTemplate(team);
			SetStatus($"队伍{Math.Clamp(team.Index, 0, 1) + 1} 的单队模板已导出：{text}");
			MigrationHelper.RevealInExplorer(text);
			return text;
		}
		catch (Exception ex)
		{
			SetStatus("导出单队模板失败：" + ex.Message);
			return null;
		}
	}

	public void ExportPreMatchTemplate()
	{
		try
		{
			string text = PreMatchExcel.ExportTemplate();
			SetStatus("赛前信息模板已导出：" + text + "（模板不含上场信息，上场请在卡片里勾选）");
			MigrationHelper.RevealInExplorer(text);
		}
		catch (Exception ex)
		{
			SetStatus("导出模板失败：" + ex.Message);
		}
	}

	public void ImportPreMatchFromExcel()
	{
		string text = null;
		try
		{
			OpenFileDialog openFileDialog = new OpenFileDialog
			{
				Title = "导入赛前信息（Excel 模板）",
				Filter = "Excel 工作簿 (*.xlsx)|*.xlsx|所有文件 (*.*)|*.*",
				DefaultExt = ".xlsx",
				InitialDirectory = AppPaths.BaseDirectory,
				CheckFileExists = true
			};
			if (File.Exists(PreMatchExcel.DefaultTemplatePath))
			{
				openFileDialog.FileName = "赛前信息模板.xlsx";
			}
			if (openFileDialog.ShowDialog(this) == true)
			{
				text = openFileDialog.FileName;
			}
		}
		catch
		{
			if (File.Exists(PreMatchExcel.DefaultTemplatePath))
			{
				text = PreMatchExcel.DefaultTemplatePath;
			}
		}
		if (!string.IsNullOrEmpty(text))
		{
			ImportPreMatchFromFile(text);
		}
	}

	public void ImportPreMatchFromFile(string file)
	{
		PreMatchImportResult preMatchImportResult = PreMatchExcel.Import(file);
		if (!preMatchImportResult.Success || preMatchImportResult.Info == null)
		{
			SetStatus("导入失败（" + System.IO.Path.GetFileName(file) + "）：" + preMatchImportResult.Describe());
			return;
		}
		_project.PreMatch.CopyFrom(preMatchImportResult.Info);
		RefreshPreMatchCards();
		ValidatePreMatch(announceSuccess: false);
		SetStatus("已从 " + System.IO.Path.GetFileName(file) + " 导入队名与选手 ID（模板不含上场信息）。" + ((preMatchImportResult.Issues.Count > 0) ? ("提示：" + preMatchImportResult.Describe()) : "请勾选上场：求生者 4 名 / 监管者 1 名。"));
	}

	internal TextBox BuildScheduleNumberBox(string fieldLabel, Action<int> write)
	{
		return _schedulePanel?.BuildScheduleNumberBox(fieldLabel, write) ?? EditorChrome.TextBox("0", 30.0);
	}

	public void PopulateDemoPreMatch()
	{
		PreMatchInfo preMatch = _project.PreMatch;
		string[] array = new string[5] { "EDG_Sur1", "EDG_Sur2", "EDG_Sur3", "EDG_Sur4", "EDG_Sur5" };
		string[] array2 = new string[5] { "GG_Sur1", "GG_Sur2", "GG_Sur3", "GG_Sur4", "GG_Sur5" };
		preMatch.Team1.Name = "示例战队 A";
		preMatch.Team1.ThemeColor = "#3D8BB5";
		preMatch.Team1.Survivors.Clear();
		string[] array3 = array;
		foreach (string name in array3)
		{
			preMatch.Team1.Survivors.Add(new PreMatchPlayer
			{
				Name = name,
				Camp = PlayerCamp.Sur
			});
		}
		preMatch.Team1.Hunters.Clear();
		preMatch.Team1.Hunters.Add(new PreMatchPlayer
		{
			Name = "A_Hun1",
			Camp = PlayerCamp.Hun
		});
		preMatch.Team1.Hunters.Add(new PreMatchPlayer
		{
			Name = "A_Hun2",
			Camp = PlayerCamp.Hun
		});
		preMatch.Team2.Name = "示例战队 B";
		preMatch.Team2.ThemeColor = "#C0504D";
		preMatch.Team2.Survivors.Clear();
		array3 = array2;
		foreach (string name2 in array3)
		{
			preMatch.Team2.Survivors.Add(new PreMatchPlayer
			{
				Name = name2,
				Camp = PlayerCamp.Sur
			});
		}
		preMatch.Team2.Hunters.Clear();
		preMatch.Team2.Hunters.Add(new PreMatchPlayer
		{
			Name = "B_Hun1",
			Camp = PlayerCamp.Hun
		});
		for (int j = 0; j < 4; j++)
		{
			preMatch.Team1.SetOnField(preMatch.Team1.Survivors[j], onField: true);
		}
		preMatch.Team1.SetOnField(preMatch.Team1.Hunters[0], onField: true);
		int[] array4 = new int[4] { 0, 2, 3, 4 };
		foreach (int index in array4)
		{
			preMatch.Team2.SetOnField(preMatch.Team2.Survivors[index], onField: true);
		}
		preMatch.Team2.SetOnField(preMatch.Team2.Hunters[0], onField: true);
		RefreshPreMatchCards();
		SetStatus("已填入演示用赛前信息（" + preMatch.Describe() + "）");
	}

	public void PopulateDemoSchedule()
	{
		MatchSchedule schedule = _project.Schedule;
		MatchRuleSet rules = _project.Rules;
		schedule.SyncFromPreMatch(_project.PreMatch);
		ObservableCollection<GamePoolItem> items = _project.Pools.Maps.Items;
		ObservableCollection<GamePoolItem> items2 = _project.Pools.Survivors.Items;
		ObservableCollection<GamePoolItem> items3 = _project.Pools.Hunters.Items;
		if (items.Count == 0 || items2.Count == 0 || items3.Count == 0)
		{
			SetStatus("演示赛程没填：池子里没有地图 / 求生角色 / 监管角色");
			return;
		}
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
		foreach (MatchBoUsage item2 in rules.BuildUsage(_project.PreMatch.BestOf).Take(3))
		{
			MatchHalf[] array = new MatchHalf[2]
			{
				MatchHalf.Upper,
				MatchHalf.Lower
			};
			foreach (MatchHalf matchHalf in array)
			{
				MatchHalfRecord orCreate = schedule.GetOrCreate(item2.GameNumber, matchHalf, item2.IsTiebreak);
				orCreate.Home.Camp = ((matchHalf != MatchHalf.Upper) ? PlayerCamp.Hun : PlayerCamp.Sur);
				orCreate.Away.Camp = ((matchHalf == MatchHalf.Upper) ? PlayerCamp.Hun : PlayerCamp.Sur);
				SeedDemoOnField(orCreate, _project.PreMatch);
				foreach (ScheduleSlot item3 in ScheduleSlotPlanner.ForHalf(rules, item2.GameNumber, matchHalf, orCreate))
				{
					GamePoolItem item;
					if (item3.IsMap)
					{
						item = items[num++ % items.Count];
					}
					else
					{
						item = ((item3.CharacterCamp == PlayerCamp.Hun) ? items3[num3++ % items3.Count] : items2[num2++ % items2.Count]);
					}
					if (ScheduleSlotStore.Write(schedule, orCreate, item3, item, out string _))
					{
						num4++;
					}
				}
				MatchHalfRecord matchHalfRecord = orCreate;
				int num5 = ((matchHalf == MatchHalf.Upper) ? (item2.GameNumber switch
				{
					1 => 3, 
					2 => 1, 
					_ => 2, 
				}) : (item2.GameNumber switch
				{
					1 => 1, 
					2 => 3, 
					_ => 2, 
				}));
				int value = num5;
				matchHalfRecord.SurvivorEscapes = value;
				orCreate.DurationSeconds = 480 + item2.GameNumber * 60 + ((matchHalf == MatchHalf.Lower) ? 60 : 0);
			}
		}
		int value2 = schedule.DeriveAssignments(_project.PreMatch);
		schedule.RebuildGlobalBans(rules, _project.Pools);
		RefreshSchedulePanel();
		SetStatus($"已填入演示用赛程（{num4} 个槽位 · 归属 {value2} 条 · {schedule.Describe()}）" + DescribeScheduleIssues());
	}

	private static void SeedDemoOnField(MatchHalfRecord record, PreMatchInfo info)
	{
		PreMatchTeam preMatchTeam = record.TeamForCamp(info, PlayerCamp.Sur);
		PreMatchTeam preMatchTeam2 = record.TeamForCamp(info, PlayerCamp.Hun);
		List<string> list = ((preMatchTeam == null) ? new List<string>() : (from p in preMatchTeam.Survivors
			select p.Name.Trim() into n
			where n.Length > 0
			select n).Take(4).ToList());
		string error;
		for (int num = 0; num < 4; num++)
		{
			record.TrySetOnFieldSurvivor(num, (num < list.Count) ? list[num] : null, out error);
		}
		string playerId = preMatchTeam2?.Hunters.Select((PreMatchPlayer p) => p.Name.Trim()).FirstOrDefault((string n) => n.Length > 0);
		record.TrySetOnFieldHunter(playerId, out error);
	}

	public void SetRecordFps(int fps)
	{
		ChangeOutputSetting(() =>
		{
			_project.RecordFps = fps;
		}, "录制帧率已更新", restartRecord: true, restartStream: false);
	}

	public void SetStreamFps(int fps)
	{
		ChangeOutputSetting(() =>
		{
			_project.StreamFps = fps;
		}, "推流帧率已更新", restartRecord: false, restartStream: true);
	}

	public void SetRecordResolution(int height)
	{
		ChangeOutputSetting(() =>
		{
			_project.RecordHeight = height;
		}, "录制分辨率已更新", restartRecord: true, restartStream: false);
	}

	public void SetStreamResolution(int height)
	{
		ChangeOutputSetting(() =>
		{
			_project.StreamHeight = height;
		}, "推流分辨率已更新", restartRecord: false, restartStream: true);
	}

	private void ChangeOutputSetting(Action apply, string label, bool restartRecord, bool restartStream)
	{
		string outputSettingsSummary = OutputSettingsSummary;
		apply();
		string outputSettingsSummary2 = OutputSettingsSummary;
		if (outputSettingsSummary == outputSettingsSummary2)
		{
			SetStatus($"{label}（设置没有变化）：{OutputSettingsSummary}\u3000·\u3000合成 {TargetFps} fps。");
			return;
		}
		string text = string.Empty;
		if (restartRecord && _recorder != null)
		{
			ToggleRecord();
			ToggleRecord();
			text += " 录制已按新设置重开一个文件。";
		}
		if (restartStream && _streamSink != null)
		{
			ToggleStream();
			bool flag = RestartStreamWithLastUrl();
			text += (flag ? " 推流已按新设置重连。" : " 推流已停止（地址没记住或 ffmpeg 不在 PATH 上，请手动重开）。");
		}
		SetStatus($"{label}\u3000·\u3000录制 {OutputRate.DescribeOutput(_project.RecordFps, _project.RecordHeight)}（{OutputRate.VideoBitrateKbps(_project.RecordFps)} kbps） ｜ 推流 {OutputRate.DescribeOutput(_project.StreamFps, _project.StreamHeight)}（{_project.StreamBitrateKbps} kbps）\u3000·\u3000合成 {TargetFps} fps" + ((text.Length > 0) ? ("。" + text) : "。"));
	}

	private void OnProjectPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		switch (e.PropertyName)
		{
		case "TargetFps":
		case "RecordFps":
		case "StreamFps":
			if (_outputHub != null)
			{
				_outputHub.ApplyOutputSettings(_project.RecordFps, _project.StreamFps);
			}
			UpdatePreviewInfo();
			break;
		case "RecordHeight":
		case "StreamHeight":
			UpdatePreviewInfo();
			break;
		}
	}

	public void ToggleMonitor()
	{
		if (_project.Audio.Monitor.IsRunning)
		{
			_project.Audio.StopMonitoring();
			SetStatus("已停止监听输出。");
			OnMonitorStatusChanged();
			return;
		}
		IReadOnlyList<AudioDeviceInfo> readOnlyList = AudioDevices.Outputs();
		if (readOnlyList.Count == 0)
		{
			MessageBox.Show(this, "没有可用的输出设备。", "没有设备", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			return;
		}
		PickerWindow pickerWindow = new PickerWindow("选择监听输出设备", "混音结果会被送到这个设备上播放。\n提醒：如果同时存在「音频输出回环」源，不要把它监听回同一个设备，否则会啸叫。", readOnlyList.Select((AudioDeviceInfo d) => new PickerItem(d.Display, d)))
		{
			Owner = this
		};
		pickerWindow.RescanRequested += (PickerWindow p) =>
		{
			p.SetItems(from d in AudioDevices.Outputs()
				select new PickerItem(d.Display, d));
		};
		if (pickerWindow.ShowDialog() == true && !(pickerWindow.Selected == null))
		{
			AudioDeviceInfo audioDeviceInfo = (AudioDeviceInfo)pickerWindow.Selected.Value;
			_project.MonitorDeviceId = audioDeviceInfo.Id;
			_project.Audio.StartMonitoring(audioDeviceInfo.Id);
			SetStatus("监听输出：" + _project.Audio.Monitor.Status);
			OnMonitorStatusChanged();
		}
	}

	internal bool RestartStreamWithLastUrl()
	{
		if (_outputHub == null)
		{
			return false;
		}
		if (string.IsNullOrWhiteSpace(_lastStreamUrl) || FfmpegStreamSink.FindFfmpeg() == null)
		{
			return false;
		}
		string lastStreamUrl = _lastStreamUrl;
		FfmpegStreamSink ffmpegStreamSink = new FfmpegStreamSink();
		if (!ffmpegStreamSink.Start(lastStreamUrl, StreamWidth, StreamHeight, _project.StreamFps, _project.StreamBitrateKbps, 160, _lastStreamTlsVerify, _outputHub.TargetFps, _outputHub.Compositor.Width, _outputHub.Compositor.Height, _project.StreamDelaySeconds))
		{
			SetStatus(ffmpegStreamSink.Status);
			ffmpegStreamSink.Dispose();
			return false;
		}
		_outputHub.AddAudioSink(ffmpegStreamSink);
		_outputHub.AddVideoSink(ffmpegStreamSink);
		_streamSink = ffmpegStreamSink;
		AttachStreamStatus(ffmpegStreamSink);
		SyncButtonTexts();
		OnStreamStarted();
		return true;
	}

	private void AttachStreamStatus(FfmpegStreamSink sink)
	{
		DetachStreamStatus();
		Action value = (_streamSinkStatusHandler = () =>
		{
			if (_streamSink == sink)
			{
				Dispatcher.BeginInvoke((Action)(() =>
				{
					if (_streamSink == sink)
					{
						SetStatus(sink.Status);
					}
				}));
			}
		});
		sink.StatusChanged += value;
	}

	private void DetachStreamStatus()
	{
		if (_streamSinkStatusHandler == null)
		{
			return;
		}
		try
		{
			FfmpegStreamSink streamSink = _streamSink;
			if (streamSink != null)
			{
				streamSink.StatusChanged -= _streamSinkStatusHandler;
			}
		}
		catch
		{
		}
		_streamSinkStatusHandler = null;
	}

	internal bool StartStreamForProbe(string url, bool tlsVerify = true, int delaySeconds = 0)
	{
		if (_outputHub == null || _streamSink != null)
		{
			return false;
		}
		if (string.IsNullOrWhiteSpace(url) || FfmpegStreamSink.FindFfmpeg() == null)
		{
			return false;
		}
		FfmpegStreamSink ffmpegStreamSink = new FfmpegStreamSink();
		if (!ffmpegStreamSink.Start(url, StreamWidth, StreamHeight, _project.StreamFps, _project.StreamBitrateKbps, 160, tlsVerify, _outputHub.TargetFps, _outputHub.Compositor.Width, _outputHub.Compositor.Height, delaySeconds))
		{
			SetStatus(ffmpegStreamSink.Status);
			ffmpegStreamSink.Dispose();
			return false;
		}
		_outputHub.AddAudioSink(ffmpegStreamSink);
		_outputHub.AddVideoSink(ffmpegStreamSink);
		_streamSink = ffmpegStreamSink;
		AttachStreamStatus(ffmpegStreamSink);
		_lastStreamUrl = url;
		_lastStreamTlsVerify = tlsVerify;
		SyncButtonTexts();
		SetStatus(ffmpegStreamSink.Status);
		UpdatePreviewInfo();
		OnStreamStarted();
		return true;
	}

	public void AppendOutputStatusToPreview()
	{
		if (_outputHub != null)
		{
			string text = $"{OutputSettingsSummary} · 合成 {OutputRate.Describe(_outputHub.TargetFps)}（录制 {OutputRate.VideoBitrateKbps(_project.RecordFps)} kbps / 推流 {_project.StreamBitrateKbps} kbps）";
			if (_recorder != null)
			{
				text += $"\u3000|\u3000录制中 {_recorder.VideoFrames} 帧 → {System.IO.Path.GetFileName(_recorder.OutputPath)}";
			}
			if (_streamSink != null)
			{
				text += $"\u3000|\u3000推流中 {_streamSink.VideoFrames} 帧（丢 {_streamSink.VideoDropped}）";
			}
			PreviewInfoText.Text = text + "\u3000|\u3000" + PreviewInfoText.Text;
		}
	}

	public void ToggleStream()
	{
		if (_outputHub == null)
		{
			return;
		}
		if (_streamSink != null)
		{
			FfmpegStreamSink streamSink = _streamSink;
			DetachStreamStatus();
			_streamSink = null;
			_outputHub.RemoveAudioSink(streamSink);
			_outputHub.RemoveVideoSink(streamSink);
			streamSink.Stop();
			string status = streamSink.Status;
			streamSink.Dispose();
			string text = OnStreamStopped(_recorderAutoStarted);
			SetStatus((text.Length > 0) ? (status + "\u3000·\u3000" + text) : status);
			SyncButtonTexts();
			UpdatePreviewInfo();
			return;
		}
		if (FfmpegStreamSink.FindFfmpeg() == null)
		{
			SetStatus("推流需要 ffmpeg.exe 在 PATH 上（本地录制不需要它）。装好后重试。");
			return;
		}
		var (text2, flag, num, bitrateOverride) = StreamDialog.Show(this, _lastStreamUrl, _project.StreamDelaySeconds, OutputRate.VideoBitrateKbps(_project.StreamFps), _project.StreamBitrateKbpsOverride);
		if (string.IsNullOrWhiteSpace(text2))
		{
			return;
		}
		_project.StreamBitrateKbpsOverride = bitrateOverride;
		FfmpegStreamSink ffmpegStreamSink = new FfmpegStreamSink();
		if (!ffmpegStreamSink.Start(text2, StreamWidth, StreamHeight, _project.StreamFps, _project.StreamBitrateKbps, 160, flag, _outputHub.TargetFps, _outputHub.Compositor.Width, _outputHub.Compositor.Height, num))
		{
			SetStatus(ffmpegStreamSink.Status);
			ffmpegStreamSink.Dispose();
			return;
		}
		_outputHub.AddAudioSink(ffmpegStreamSink);
		_outputHub.AddVideoSink(ffmpegStreamSink);
		_streamSink = ffmpegStreamSink;
		AttachStreamStatus(ffmpegStreamSink);
		_lastStreamUrl = text2;
		_lastStreamTlsVerify = flag;
		if (_project.StreamDelaySeconds != num)
		{
			_project.StreamDelaySeconds = num;
		}
		SyncButtonTexts();
		SetStatus(ffmpegStreamSink.Status);
		OnStreamStarted();
		UpdatePreviewInfo();
	}

	public void ToggleRecord(bool auto = false)
	{
		if (_outputHub == null)
		{
			return;
		}
		if (_recorder != null)
		{
			Mp4RecorderSink recorder = _recorder;
			_recorder = null;
			_recorderAutoStarted = false;
			recorder.Stop();
			_outputHub.RemoveAudioSink(recorder);
			_outputHub.RemoveVideoSink(recorder);
			SetStatus(recorder.Status);
			recorder.Dispose();
			SyncButtonTexts();
			UpdatePreviewInfo();
			return;
		}
		_recorderAutoStarted = false;
		Mp4RecorderSink mp4RecorderSink = new Mp4RecorderSink();
		string text;
		try
		{
			text = System.IO.Path.Combine(AppPaths.EnsureRecordingDirectory(), $"record-{DateTime.Now:yyyyMMdd-HHmmss}.mp4");
		}
		catch (Exception ex)
		{
			SetStatus("无法创建录制目录 " + AppPaths.RecordingDirectory + "：" + ex.Message);
			mp4RecorderSink.Dispose();
			return;
		}
		if (!mp4RecorderSink.Start(text, RecordWidth, RecordHeight, _project.RecordFps, null, 160000, _outputHub.TargetFps))
		{
			SetStatus("录制启动失败：" + (mp4RecorderSink.LastError ?? "未知原因"));
			mp4RecorderSink.Dispose();
			return;
		}
		_outputHub.AddAudioSink(mp4RecorderSink);
		_outputHub.AddVideoSink(mp4RecorderSink);
		_recorder = mp4RecorderSink;
		_recorderAutoStarted = auto;
		SyncButtonTexts();
		SetStatus(auto ? $"录制中 {OutputRate.DescribeOutput(_project.RecordFps, _project.RecordHeight)} → {text}\u3000·\u3000已随推流自动开始录制" : ("录制中 " + OutputRate.DescribeOutput(_project.RecordFps, _project.RecordHeight) + " → " + text));
		UpdatePreviewInfo();
	}

	internal void OnStreamStarted()
	{
		if (!_autoRecordOnStream)
		{
			return;
		}
		if (_recorder != null)
		{
			SetStatus("推流中，继续录制当前文件（这份录制是手动开始的，不会被推流停止）。");
			return;
		}
		ToggleRecord(auto: true);
		if (_recorder != null && _streamSink != null)
		{
			SetStatus(_streamSink.Status + "\u3000·\u3000已随推流自动开始录制 → " + System.IO.Path.GetFileName(_recorder.OutputPath));
		}
	}

	internal string OnStreamStopped(bool wasAutoRecording)
	{
		if (wasAutoRecording && _recorder != null)
		{
			ToggleRecord();
			return "已停止随推流自动开始的录制";
		}
		_recorderAutoStarted = false;
		if (_recorder == null)
		{
			return string.Empty;
		}
		return "当前录制是手动开始的，继续录制";
	}

	public void SaveProject()
	{
		try
		{
			_project.Save(AppPaths.DefaultProjectPath);
			SetStatus("工程已保存：" + AppPaths.DefaultProjectPath);
		}
		catch (Exception ex)
		{
			SetStatus("保存失败：" + ex.Message);
		}
	}

	public void LoadProject()
	{
		string defaultProjectPath = AppPaths.DefaultProjectPath;
		if (!File.Exists(defaultProjectPath))
		{
			MessageBox.Show(this, "还没有保存过工程。", "没有工程文件", MessageBoxButton.OK, MessageBoxImage.Asterisk);
			return;
		}
		try
		{
			string monitorDeviceId = _project.MonitorDeviceId;
			DetachProject();
			AttachProject(DirectorProject.Load(defaultProjectPath));
			SetStatus("已重新载入工程：" + defaultProjectPath);
			if (monitorDeviceId != null && _project.MonitorDeviceId == null)
			{
				_project.MonitorDeviceId = monitorDeviceId;
			}
		}
		catch (Exception ex)
		{
			SetStatus("载入失败：" + ex.Message);
		}
	}

	public void AddScene()
	{
		DirectorScene directorScene = _project.AddScene();
		_project.CurrentScene = directorScene;
		SetStatus("已新建场景：" + directorScene.Name);
	}

	public void RemoveCurrentScene()
	{
		if (_project.CurrentScene != null)
		{
			if (_project.Scenes.Count <= 1)
			{
				MessageBox.Show(this, "至少要保留一个场景。", "不能删除", MessageBoxButton.OK, MessageBoxImage.Asterisk);
				return;
			}
			_project.RemoveScene(_project.CurrentScene);
			SetStatus("场景已删除。");
		}
	}

	private void OnMoveVideoSourceUpClick(object sender, RoutedEventArgs e)
	{
		if (sender is Button { Tag: VideoSource source }) MoveVideoSource(source, -1);
	}

	private void OnMoveVideoSourceDownClick(object sender, RoutedEventArgs e)
	{
		if (sender is Button { Tag: VideoSource source }) MoveVideoSource(source, 1);
	}

	private void MoveVideoSource(VideoSource source, int delta)
	{
		DirectorScene? scene = _project.CurrentScene;
		if (scene == null) return;
		int index = scene.Items.ToList().FindIndex(item => item.SourceId == source.Id);
		int target = index + delta;
		if (index < 0 || target < 0 || target >= scene.Items.Count) return;

		scene.Items.Move(index, target);
		UpdateProjectView();
		RebuildPreview();
		SetStatus($"视频流层级：{source.Name} → 第 {target + 1} 层（最上层为最后一项）");
	}

	private void OnRemoveSourceClick(object sender, RoutedEventArgs e)
	{
		if (sender is Button { Tag: DirectorSource tag })
		{
			RemoveSource(tag);
		}
	}

	public void RemoveSource(DirectorSource source)
	{
		IReadOnlyList<ApplicationAudioSource> readOnlyList = ((source is VideoSource video) ? _project.LinkedAudioSourcesFor(video) : Array.Empty<ApplicationAudioSource>());
		IReadOnlyList<ApplicationAudioSource> readOnlyList2 = readOnlyList;
		IReadOnlyList<MediaAudioSource> readOnlyList3 = ((source is VideoSource video2) ? _project.MediaAudioSourcesFor(video2) : Array.Empty<MediaAudioSource>());
		IReadOnlyList<MediaAudioSource> readOnlyList4 = readOnlyList3;
		if (readOnlyList2.Count > 0 || readOnlyList4.Count > 0)
		{
			string value = string.Join("、", readOnlyList2.Select((ApplicationAudioSource audio) => "「" + audio.Name + "」").Concat(readOnlyList4.Select((MediaAudioSource audio) => "「" + audio.Name + "」")));
			string text = (LastSourceRemovalPromptForProbe = $"删除「{source.Name}」会同时移除它的联动音频{value}。继续？");
			string messageBoxText = text;
			Func<DirectorSource, IReadOnlyList<ApplicationAudioSource>, bool> sourceRemovalConfirmationForProbe = SourceRemovalConfirmationForProbe;
			bool flag;
			if (sourceRemovalConfirmationForProbe == null)
			{
				if (App.AutomationMode)
				{
					goto IL_014a;
				}
				flag = MessageBox.Show(this, messageBoxText, "删除视频源", MessageBoxButton.YesNo, MessageBoxImage.Exclamation) == MessageBoxResult.Yes;
			}
			else
			{
				flag = sourceRemovalConfirmationForProbe(source, readOnlyList2);
			}
			if (!flag)
			{
				return;
			}
		}
		goto IL_014a;
		IL_014a:
		_project.Remove(source);
		int num = readOnlyList2.Count + readOnlyList4.Count;
		SetStatus((num > 0) ? $"已移除源：{source.Name}，并移除联动音频 {num} 路" : ("已移除源：" + source.Name));
	}

	internal void RemoveSourceForProbe(DirectorSource source)
	{
		Func<DirectorSource, IReadOnlyList<ApplicationAudioSource>, bool> sourceRemovalConfirmationForProbe = SourceRemovalConfirmationForProbe;
		SourceRemovalConfirmationForProbe = (DirectorSource _, IReadOnlyList<ApplicationAudioSource> _) => true;
		try
		{
			RemoveSource(source);
		}
		finally
		{
			SourceRemovalConfirmationForProbe = sourceRemovalConfirmationForProbe;
		}
	}

	protected override void OnClosing(CancelEventArgs e)
	{
		base.OnClosing(e);
		if (_shuttingDown)
		{
			return;
		}
		_shuttingDown = true;
		_meterTimer.Stop();
		if (_standalonePreview != null)
		{
			try
			{
				_standalonePreview.Close();
			}
			catch
			{
			}
			_standalonePreview = null;
		}
		if (AutoSaveOnClose)
		{
			try
			{
				_project.Save(AppPaths.DefaultProjectPath);
			}
			catch
			{
			}
		}
		DetachProject();
	}
}