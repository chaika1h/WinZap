using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// WinUI names the colours of its controls' parts ("ComboBoxBackground"), and
/// each name stands for one of the theme's colours. In a running app those
/// names keep to the theme WinZap started in: after a switch to dark, a drop-
/// down list stayed white, a dialog too, and a check box's words black, and
/// after one to light the left bar's icon under the pointer was white. So the names are
/// given WinZap's own brushes here (<see cref="Theme"/>), which take the new
/// theme's colour in place, in every window.
/// </summary>
internal static class ControlColours
{
    /// <summary>A colour of the theme's, and the names that stand for it, as
    /// WinUI's own dictionaries pair them.</summary>
    private static readonly (string Colour, string Names)[] Parts =
    [
        ("AccentFillColorDefaultBrush",
            "AccentButtonBackground CheckBoxCheckBackgroundFillChecked "
            + "CheckBoxCheckBackgroundFillIndeterminate CheckBoxCheckBackgroundStrokeChecked "
            + "CheckBoxCheckBackgroundStrokeIndeterminate ComboBoxItemPillFillBrush "
            + "GridViewItemCheckBoxSelectedBrush GridViewItemSelectedBorderBrush "
            + "ListViewItemCheckBoxSelectedBrush ListViewItemMultiArrangeOverlayTextBackground "
            + "ListViewItemSelectionIndicatorBrush ListViewItemSelectionIndicatorPointerOverBrush "
            + "ListViewItemSelectionIndicatorPressedBrush NavigationViewSelectionIndicatorForeground "
            + "ProgressBarForeground ProgressRingForegroundThemeBrush RadioButtonOuterEllipseCheckedFill "
            + "RadioButtonOuterEllipseCheckedStroke SliderThumbBackground SliderTrackValueFill "
            + "ToggleButtonBackgroundChecked ToggleSwitchFillOn ToggleSwitchStrokeOn"),
        ("AccentFillColorDisabledBrush",
            "AccentButtonBackgroundDisabled CheckBoxCheckBackgroundFillCheckedDisabled "
            + "CheckBoxCheckBackgroundFillIndeterminateDisabled GridViewItemCheckBoxSelectedDisabledBrush "
            + "GridViewItemSelectedDisabledBorderBrush ListViewItemCheckBoxSelectedDisabledBrush "
            + "ListViewItemSelectionIndicatorDisabledBrush RadioButtonOuterEllipseCheckedFillDisabled "
            + "RadioButtonOuterEllipseCheckedStrokeDisabled SliderThumbBackgroundDisabled "
            + "SliderTrackValueFillDisabled ToggleButtonBackgroundCheckedDisabled ToggleSwitchFillOnDisabled "
            + "ToggleSwitchStrokeOnDisabled"),
        ("AccentFillColorSecondaryBrush",
            "AccentButtonBackgroundPointerOver CheckBoxCheckBackgroundFillCheckedPointerOver "
            + "CheckBoxCheckBackgroundFillIndeterminatePointerOver "
            + "CheckBoxCheckBackgroundStrokeCheckedPointerOver "
            + "CheckBoxCheckBackgroundStrokeIndeterminatePointerOver "
            + "GridViewItemCheckBoxSelectedPointerOverBrush GridViewItemSelectedPointerOverBorderBrush "
            + "ListViewItemCheckBoxSelectedPointerOverBrush RadioButtonOuterEllipseCheckedFillPointerOver "
            + "RadioButtonOuterEllipseCheckedStrokePointerOver SliderThumbBackgroundPointerOver "
            + "SliderTrackValueFillPointerOver ToggleButtonBackgroundCheckedPointerOver "
            + "ToggleSwitchFillOnPointerOver ToggleSwitchStrokeOnPointerOver"),
        ("AccentFillColorTertiaryBrush",
            "AccentButtonBackgroundPressed CheckBoxCheckBackgroundFillCheckedPressed "
            + "CheckBoxCheckBackgroundFillIndeterminatePressed CheckBoxCheckBackgroundStrokeCheckedPressed "
            + "CheckBoxCheckBackgroundStrokeIndeterminatePressed GridViewItemCheckBoxSelectedPressedBrush "
            + "GridViewItemSelectedPressedBorderBrush ListViewItemCheckBoxSelectedPressedBrush "
            + "RadioButtonOuterEllipseCheckedFillPressed RadioButtonOuterEllipseCheckedStrokePressed "
            + "SliderThumbBackgroundPressed SliderTrackValueFillPressed ToggleButtonBackgroundCheckedPressed "
            + "ToggleSwitchFillOnPressed ToggleSwitchStrokeOnPressed"),
        ("AccentTextFillColorDisabledBrush", "HyperlinkButtonForegroundDisabled"),
        ("AccentTextFillColorPrimaryBrush", "HyperlinkButtonForeground InfoBarHyperlinkButtonForeground"),
        ("AccentTextFillColorSecondaryBrush", "HyperlinkButtonForegroundPointerOver"),
        ("AccentTextFillColorTertiaryBrush", "HyperlinkButtonForegroundPressed"),
        ("AcrylicBackgroundFillColorDefaultBrush", "AutoSuggestBoxSuggestionsListBackground"),
        ("AcrylicInAppFillColorDefaultBrush",
            "ComboBoxDropDownBackground FlyoutPresenterBackground ScrollBarTrackFill "
            + "ScrollBarTrackFillDisabled ScrollBarTrackFillPointerOver ScrollBarTrackStroke "
            + "ScrollBarTrackStrokeDisabled ScrollBarTrackStrokePointerOver ToolTipBackgroundBrush"),
        ("CardStrokeColorDefaultBrush", "ContentDialogSeparatorBorderBrush InfoBarBorderBrush"),
        ("CircleElevationBorderBrush",
            "RadioButtonCheckGlyphStroke RadioButtonCheckGlyphStrokeDisabled "
            + "RadioButtonCheckGlyphStrokePointerOver RadioButtonCheckGlyphStrokePressed "
            + "ToggleSwitchKnobStrokeOn"),
        ("ControlAltFillColorDisabledBrush",
            "CheckBoxCheckBackgroundFillUncheckedDisabled RadioButtonOuterEllipseFillDisabled"),
        ("ControlAltFillColorQuarternaryBrush",
            "CheckBoxCheckBackgroundFillUncheckedPressed ComboBoxFocusedDropDownBackgroundPointerPressed "
            + "RadioButtonOuterEllipseFillPressed"),
        ("ControlAltFillColorSecondaryBrush",
            "CheckBoxCheckBackgroundFillUnchecked ListViewItemCheckBoxBrush ListViewItemCheckBoxDisabledBrush "
            + "ListViewItemCheckBoxPointerOverBrush ListViewItemCheckBoxPressedBrush "
            + "RadioButtonOuterEllipseFill ToggleSwitchFillOff"),
        ("ControlAltFillColorTertiaryBrush",
            "CheckBoxCheckBackgroundFillUncheckedPointerOver RadioButtonOuterEllipseFillPointerOver"),
        ("ControlElevationBorderBrush",
            "ButtonBorderBrush ButtonBorderBrushPointerOver ComboBoxBorderBrush "
            + "ComboBoxBorderBrushPointerOver RepeatButtonBorderBrush RepeatButtonBorderBrushPointerOver "
            + "SliderThumbBorderBrush ToggleButtonBorderBrush ToggleButtonBorderBrushIndeterminate "
            + "ToggleButtonBorderBrushIndeterminatePointerOver ToggleButtonBorderBrushPointerOver"),
        ("ControlFillColorDefaultBrush",
            "ButtonBackground ComboBoxBackground ComboBoxBackgroundFocused RepeatButtonBackground "
            + "TextControlBackground ToggleButtonBackground ToggleButtonBackgroundIndeterminate"),
        ("ControlFillColorDisabledBrush",
            "ButtonBackgroundDisabled ComboBoxBackgroundDisabled NavigationViewButtonBackgroundDisabled "
            + "RepeatButtonBackgroundDisabled TextControlBackgroundDisabled ToggleButtonBackgroundDisabled "
            + "ToggleButtonBackgroundIndeterminateDisabled"),
        ("ControlFillColorInputActiveBrush", "SliderInlineTickBarFill TextControlBackgroundFocused"),
        ("ControlFillColorSecondaryBrush",
            "ButtonBackgroundPointerOver ComboBoxBackgroundPointerOver RepeatButtonBackgroundPointerOver "
            + "TextControlBackgroundPointerOver ToggleButtonBackgroundIndeterminatePointerOver "
            + "ToggleButtonBackgroundPointerOver"),
        ("ControlFillColorTertiaryBrush",
            "ButtonBackgroundPressed ComboBoxBackgroundPressed RepeatButtonBackgroundPressed "
            + "ToggleButtonBackgroundIndeterminatePressed ToggleButtonBackgroundPressed"),
        ("ControlSolidFillColorDefaultBrush",
            "GridViewItemSelectedInnerBorderBrush SliderOuterThumbBackground"),
        ("ControlStrokeColorDefaultBrush",
            "ButtonBorderBrushDisabled ButtonBorderBrushPressed ComboBoxBorderBrushDisabled "
            + "ComboBoxBorderBrushPressed ProgressBarBorderBrush RepeatButtonBorderBrushDisabled "
            + "RepeatButtonBorderBrushPressed TextControlBorderBrushDisabled ToggleButtonBorderBrushDisabled "
            + "ToggleButtonBorderBrushIndeterminateDisabled ToggleButtonBorderBrushIndeterminatePressed "
            + "ToggleButtonBorderBrushPressed"),
        ("ControlStrongFillColorDefaultBrush",
            "ScrollBarButtonArrowForeground ScrollBarButtonBackgroundPressed ScrollBarPanningThumbBackground "
            + "ScrollBarThumbBackground ScrollBarThumbFill ScrollBarThumbFillPointerOver "
            + "ScrollBarThumbFillPressed SliderTickBarFill SliderTrackFill SliderTrackFillPointerOver "
            + "SliderTrackFillPressed"),
        ("ControlStrongFillColorDisabledBrush",
            "ScrollBarButtonArrowForegroundDisabled ScrollBarPanningThumbBackgroundDisabled "
            + "ScrollBarThumbFillDisabled SliderTickBarFillDisabled SliderTrackFillDisabled"),
        ("ControlStrongStrokeColorDefaultBrush",
            "CheckBoxCheckBackgroundStrokeUnchecked CheckBoxCheckBackgroundStrokeUncheckedPointerOver "
            + "GridViewItemCheckBoxBorderBrush GridViewItemCheckBoxPointerOverBorderBrush "
            + "ListViewItemCheckBoxBorderBrush ListViewItemCheckBoxPointerOverBorderBrush "
            + "ListViewItemCheckBoxPressedBorderBrush RadioButtonOuterEllipseStroke "
            + "RadioButtonOuterEllipseStrokePointerOver ToggleSwitchStrokeOff"),
        ("ControlStrongStrokeColorDisabledBrush",
            "CheckBoxCheckBackgroundStrokeCheckedDisabled CheckBoxCheckBackgroundStrokeIndeterminateDisabled "
            + "CheckBoxCheckBackgroundStrokeUncheckedDisabled CheckBoxCheckBackgroundStrokeUncheckedPressed "
            + "GridViewItemCheckBoxDisabledBorderBrush GridViewItemCheckBoxPressedBorderBrush "
            + "ListViewItemCheckBoxDisabledBorderBrush RadioButtonOuterEllipseStrokeDisabled "
            + "RadioButtonOuterEllipseStrokePressed"),
        ("DividerStrokeColorDefaultBrush",
            "MenuFlyoutSeparatorBackground NavigationViewItemSeparatorForeground"),
        ("FocusStrokeColorOuterBrush",
            "ComboBoxBackgroundBorderBrushFocused GridViewItemFocusBorderBrush "
            + "GridViewItemFocusVisualPrimaryBrush ListViewItemFocusBorderBrush "
            + "ListViewItemFocusVisualPrimaryBrush"),
        ("LayerFillColorAltBrush", "ContentDialogTopOverlay"),
        ("SolidBackgroundFillColorBaseBrush", "ContentDialogBackground"),
        ("SubtleFillColorDisabledBrush",
            "ComboBoxItemBackgroundDisabled ComboBoxItemBorderBrushDisabled HyperlinkButtonBackgroundDisabled"),
        ("SubtleFillColorSecondaryBrush",
            "ComboBoxDropDownBackgroundPointerOver ComboBoxItemBackgroundPointerOver "
            + "ComboBoxItemBackgroundSelected ComboBoxItemBackgroundSelectedDisabled "
            + "ComboBoxItemBackgroundSelectedPressed ComboBoxItemBorderBrushPointerOver "
            + "ComboBoxItemBorderBrushSelected ComboBoxItemBorderBrushSelectedDisabled "
            + "ComboBoxItemBorderBrushSelectedPressed GridViewItemBackgroundPointerOver "
            + "GridViewItemBackgroundSelectedDisabled GridViewItemBackgroundSelectedPressed "
            + "HyperlinkButtonBackgroundPointerOver ListViewItemBackgroundPointerOver "
            + "ListViewItemBackgroundSelected ListViewItemBackgroundSelectedDisabled "
            + "ListViewItemBackgroundSelectedPressed MenuFlyoutItemBackgroundPointerOver "
            + "MenuFlyoutSubItemBackgroundPointerOver MenuFlyoutSubItemBackgroundSubMenuOpened "
            + "NavigationViewButtonBackgroundPointerOver NavigationViewItemBackgroundPointerOver "
            + "NavigationViewItemBackgroundSelected NavigationViewItemBackgroundSelectedPressed "
            + "ScrollBarButtonBackgroundPointerOver TextControlButtonBackgroundPointerOver"),
        ("SubtleFillColorTertiaryBrush",
            "ComboBoxDropDownBackgroundPointerPressed ComboBoxItemBackgroundPressed "
            + "ComboBoxItemBackgroundSelectedPointerOver ComboBoxItemBackgroundSelectedUnfocused "
            + "ComboBoxItemBorderBrushPressed ComboBoxItemBorderBrushSelectedPointerOver "
            + "GridViewItemBackgroundPressed GridViewItemBackgroundSelected "
            + "GridViewItemBackgroundSelectedPointerOver HyperlinkButtonBackgroundPressed "
            + "ListViewItemBackgroundPressed ListViewItemBackgroundSelectedPointerOver "
            + "ListViewItemBorderBackground MenuFlyoutItemBackgroundPressed MenuFlyoutSubItemBackgroundPressed "
            + "NavigationViewButtonBackgroundPressed NavigationViewItemBackgroundPressed "
            + "NavigationViewItemBackgroundSelectedPointerOver TextControlButtonBackgroundPressed"),
        ("SurfaceStrokeColorDefaultBrush", "ContentDialogBorderBrush"),
        ("SurfaceStrokeColorFlyoutBrush",
            "AutoSuggestBoxSuggestionsListBorderBrush ComboBoxDropDownBorderBrush FlyoutBorderThemeBrush "
            + "MenuFlyoutPresenterBorderBrush ToolTipBorderBrush"),
        ("SystemFillColorAttentionBackgroundBrush", "InfoBarInformationalSeverityBackgroundBrush"),
        ("SystemFillColorAttentionBrush", "InfoBarInformationalSeverityIconBackground"),
        ("SystemFillColorCautionBackgroundBrush", "InfoBarWarningSeverityBackgroundBrush"),
        ("SystemFillColorCautionBrush", "InfoBarWarningSeverityIconBackground"),
        ("SystemFillColorCriticalBackgroundBrush", "InfoBarErrorSeverityBackgroundBrush"),
        ("SystemFillColorCriticalBrush", "InfoBarErrorSeverityIconBackground"),
        ("SystemFillColorSuccessBackgroundBrush", "InfoBarSuccessSeverityBackgroundBrush"),
        ("SystemFillColorSuccessBrush", "InfoBarSuccessSeverityIconBackground"),
        ("TextFillColorDisabledBrush",
            "ButtonForegroundDisabled CheckBoxForegroundCheckedDisabled "
            + "CheckBoxForegroundIndeterminateDisabled CheckBoxForegroundUncheckedDisabled "
            + "ComboBoxDropDownGlyphForegroundDisabled ComboBoxForegroundDisabled "
            + "ComboBoxHeaderForegroundDisabled ComboBoxItemForegroundDisabled "
            + "ComboBoxItemForegroundSelectedDisabled ComboBoxPlaceHolderForegroundDisabled "
            + "MenuFlyoutItemForegroundDisabled MenuFlyoutItemKeyboardAcceleratorTextForegroundDisabled "
            + "MenuFlyoutSubItemChevronDisabled MenuFlyoutSubItemForegroundDisabled "
            + "NavigationViewButtonForegroundDisabled RadioButtonForegroundDisabled "
            + "RadioButtonsHeaderForegroundDisabled RepeatButtonForegroundDisabled "
            + "SliderHeaderForegroundDisabled ToggleButtonForegroundDisabled "
            + "ToggleButtonForegroundIndeterminateDisabled "
            + "ToggleMenuFlyoutItemKeyboardAcceleratorTextForegroundDisabled "
            + "ToggleSwitchContentForegroundDisabled ToggleSwitchHeaderForegroundDisabled "
            + "ToggleSwitchKnobFillOffDisabled"),
        ("TextFillColorInverseBrush",
            "InfoBarErrorSeverityIconForeground InfoBarInformationalSeverityIconForeground "
            + "InfoBarSuccessSeverityIconForeground InfoBarWarningSeverityIconForeground"),
        ("TextFillColorPrimaryBrush",
            "ButtonForeground ButtonForegroundPointerOver CheckBoxForegroundChecked "
            + "CheckBoxForegroundCheckedPointerOver CheckBoxForegroundCheckedPressed "
            + "CheckBoxForegroundIndeterminate CheckBoxForegroundIndeterminatePointerOver "
            + "CheckBoxForegroundIndeterminatePressed CheckBoxForegroundUnchecked "
            + "CheckBoxForegroundUncheckedPointerOver CheckBoxForegroundUncheckedPressed "
            + "ComboBoxDropDownForeground ComboBoxForeground ComboBoxForegroundFocused "
            + "ComboBoxForegroundFocusedPressed ComboBoxForegroundPointerOver ComboBoxHeaderForeground "
            + "ComboBoxItemForeground ComboBoxItemForegroundPointerOver ComboBoxItemForegroundSelected "
            + "ComboBoxItemForegroundSelectedPointerOver ComboBoxItemForegroundSelectedUnfocused "
            + "ContentDialogForeground GridViewItemFocusSecondaryBorderBrush GridViewItemForeground "
            + "GridViewItemForegroundSelected InfoBarMessageForeground InfoBarTitleForeground "
            + "ListViewItemFocusSecondaryBorderBrush ListViewItemForeground ListViewItemForegroundPointerOver "
            + "ListViewItemForegroundPressed ListViewItemForegroundSelected "
            + "ListViewItemForegroundSelectedPointerOver ListViewItemForegroundSelectedPressed "
            + "MenuFlyoutItemForeground MenuFlyoutItemForegroundPointerOver MenuFlyoutItemForegroundPressed "
            + "MenuFlyoutSubItemForeground MenuFlyoutSubItemForegroundPointerOver "
            + "MenuFlyoutSubItemForegroundPressed MenuFlyoutSubItemForegroundSubMenuOpened "
            + "NavigationViewButtonForegroundPointerOver NavigationViewItemForeground "
            + "NavigationViewItemForegroundPointerOver NavigationViewItemForegroundSelected "
            + "NavigationViewItemForegroundSelectedPointerOver RadioButtonForeground "
            + "RadioButtonForegroundPointerOver RadioButtonForegroundPressed RadioButtonsHeaderForeground "
            + "RepeatButtonForeground RepeatButtonForegroundPointerOver SliderHeaderForeground "
            + "TextControlForeground TextControlForegroundFocused TextControlForegroundPointerOver "
            + "ToggleButtonForeground ToggleButtonForegroundIndeterminate "
            + "ToggleButtonForegroundIndeterminatePointerOver ToggleButtonForegroundPointerOver "
            + "ToggleSwitchContentForeground ToggleSwitchHeaderForeground ToolTipForeground "
            + "ToolTipForegroundBrush"),
        ("TextFillColorSecondaryBrush",
            "ButtonForegroundPressed ComboBoxDropDownGlyphForeground ComboBoxDropDownGlyphForegroundFocused "
            + "ComboBoxEditableDropDownGlyphForeground ComboBoxForegroundPressed ComboBoxItemForegroundPressed "
            + "ComboBoxItemForegroundSelectedPressed ComboBoxPlaceHolderForeground "
            + "ComboBoxPlaceHolderForegroundFocused ComboBoxPlaceHolderForegroundFocusedPressed "
            + "ComboBoxPlaceHolderForegroundPointerOver GridViewItemForegroundPointerOver "
            + "MenuFlyoutItemKeyboardAcceleratorTextForeground "
            + "MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver "
            + "MenuFlyoutItemKeyboardAcceleratorTextForegroundPressed MenuFlyoutSubItemChevron "
            + "MenuFlyoutSubItemChevronPointerOver MenuFlyoutSubItemChevronSubMenuOpened "
            + "NavigationViewButtonForegroundPressed NavigationViewItemForegroundPressed "
            + "NavigationViewItemForegroundSelectedPressed NavigationViewItemHeaderForeground "
            + "RepeatButtonForegroundPressed ScrollBarButtonArrowForegroundPointerOver "
            + "ScrollBarButtonArrowForegroundPressed TextControlButtonForeground "
            + "TextControlButtonForegroundPointerOver ToggleButtonForegroundIndeterminatePressed "
            + "ToggleButtonForegroundPressed ToggleMenuFlyoutItemKeyboardAcceleratorTextForeground "
            + "ToggleMenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver "
            + "ToggleMenuFlyoutItemKeyboardAcceleratorTextForegroundPressed ToggleSwitchKnobFillOff "
            + "ToggleSwitchKnobFillOffPointerOver ToggleSwitchKnobFillOffPressed"),
        ("TextFillColorTertiaryBrush",
            "ComboBoxPlaceHolderForegroundPressed MenuFlyoutSubItemChevronPressed "
            + "TextControlButtonForegroundPressed"),
        ("TextOnAccentFillColorDisabledBrush",
            "AccentButtonForegroundDisabled CheckBoxCheckGlyphForegroundCheckedDisabled "
            + "CheckBoxCheckGlyphForegroundIndeterminateDisabled CheckBoxCheckGlyphForegroundUncheckedDisabled "
            + "GridViewItemCheckDisabledBrush ListViewItemCheckDisabledBrush ToggleSwitchKnobFillOnDisabled"),
        ("TextOnAccentFillColorPrimaryBrush",
            "AccentButtonForeground AccentButtonForegroundPointerOver CheckBoxCheckGlyphForegroundChecked "
            + "CheckBoxCheckGlyphForegroundCheckedPointerOver CheckBoxCheckGlyphForegroundIndeterminate "
            + "CheckBoxCheckGlyphForegroundIndeterminatePointerOver CheckBoxCheckGlyphForegroundUnchecked "
            + "CheckBoxCheckGlyphForegroundUncheckedPointerOver CheckBoxCheckGlyphForegroundUncheckedPressed "
            + "GridViewItemCheckBrush GridViewItemDragForeground ListViewItemCheckBrush "
            + "ListViewItemDragForeground ListViewItemMultiArrangeOverlayTextBorder RadioButtonCheckGlyphFill "
            + "RadioButtonCheckGlyphFillDisabled RadioButtonCheckGlyphFillPointerOver "
            + "RadioButtonCheckGlyphFillPressed ToggleButtonForegroundChecked "
            + "ToggleButtonForegroundCheckedPointerOver ToggleSwitchKnobFillOn "
            + "ToggleSwitchKnobFillOnPointerOver ToggleSwitchKnobFillOnPressed"),
        ("TextOnAccentFillColorSecondaryBrush",
            "AccentButtonForegroundPressed CheckBoxCheckGlyphForegroundCheckedPressed "
            + "CheckBoxCheckGlyphForegroundIndeterminatePressed GridViewItemCheckPressedBrush "
            + "ListViewItemCheckPressedBrush ToggleButtonForegroundCheckedPressed"),
    ];

    /// <summary>The names WinUI wants a colour for, not a brush: a switch goes
    /// from one to the other. Given a brush it went to nothing, and a switch
    /// that was off lost its edge under the pointer.</summary>
    private static readonly (string Colour, string Name)[] Bare =
    [
        ("ControlAltFillColorDisabledBrush", "ToggleSwitchFillOffDisabled"),
        ("ControlAltFillColorQuarternaryBrush", "ToggleSwitchFillOffPressed"),
        ("ControlAltFillColorTertiaryBrush", "ToggleSwitchFillOffPointerOver"),
        ("ControlStrongStrokeColorDefaultBrush", "ToggleSwitchStrokeOffPointerOver"),
        ("ControlStrongStrokeColorDefaultBrush", "ToggleSwitchStrokeOffPressed"),
        ("ControlStrongStrokeColorDisabledBrush", "ToggleSwitchStrokeOffDisabled"),
    ];

    /// <summary>The colours they stand for.</summary>
    public static IEnumerable<string> Keys => Parts.Select(part => part.Colour);

    /// <summary>Once, before a control is first shown.</summary>
    public static void Follow()
    {
        // There Windows' own few colours say what is what.
        if (new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast)
        {
            return;
        }
        ResourceDictionary resources = Application.Current.Resources;
        foreach ((string colour, string names) in Parts)
        {
            if (Theme.Brush(colour) is Brush live)
            {
                foreach (string name in names.Split(' '))
                {
                    resources[name] = live;
                }
            }
        }
        _follows = true;
        Repaint();
    }

    private static bool _follows;
    private static ResourceDictionary? _bare;

    /// <summary>A brush takes another colour where it is; a colour is given
    /// again, with every change of theme.</summary>
    public static void Repaint()
    {
        if (!_follows)
        {
            return;
        }
        var given = new System.Text.StringBuilder(
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">");
        foreach ((string colour, string name) in Bare)
        {
            if (Theme.Brush(colour) is SolidColorBrush live)
            {
                given.Append($"<Color x:Key=\"{name}\">{live.Color}</Color>");
            }
        }
        ResourceDictionary bare = Xaml.Load<ResourceDictionary>(given.Append("</ResourceDictionary>").ToString());
        IList<ResourceDictionary> merged = Application.Current.Resources.MergedDictionaries;
        if (_bare is not null)
        {
            merged.Remove(_bare);
        }
        // The last one is asked first, before WinUI's own.
        merged.Add(_bare = bare);
    }
}
