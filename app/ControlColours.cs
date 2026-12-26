using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// WinUI names the colours of its controls' parts ("ComboBoxBackground"), and
/// each name stands for one of the theme's colours. In a running app those
/// names keep to the theme WinZap started in: after a switch to dark, a drop-
/// down list stayed white and a check box's words black, and after one to
/// light the left bar's icon under the pointer was white. So the names are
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
            "AccentButtonBackground CheckBoxCheckBackgroundFillChecked CheckBoxCheckBackgroundFillIndeterminate "
            + "CheckBoxCheckBackgroundStrokeChecked CheckBoxCheckBackgroundStrokeIndeterminate "
            + "ComboBoxItemPillFillBrush GridViewItemCheckBoxSelectedBrush GridViewItemSelectedBorderBrush "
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
            + "CheckBoxCheckBackgroundFillIndeterminatePointerOver CheckBoxCheckBackgroundStrokeCheckedPointerOver "
            + "CheckBoxCheckBackgroundStrokeIndeterminatePointerOver GridViewItemCheckBoxSelectedPointerOverBrush "
            + "GridViewItemSelectedPointerOverBorderBrush ListViewItemCheckBoxSelectedPointerOverBrush "
            + "RadioButtonOuterEllipseCheckedFillPointerOver RadioButtonOuterEllipseCheckedStrokePointerOver "
            + "SliderThumbBackgroundPointerOver SliderTrackValueFillPointerOver "
            + "ToggleButtonBackgroundCheckedPointerOver ToggleSwitchFillOnPointerOver "
            + "ToggleSwitchStrokeOnPointerOver"),
        ("AccentFillColorTertiaryBrush",
            "AccentButtonBackgroundPressed CheckBoxCheckBackgroundFillCheckedPressed "
            + "CheckBoxCheckBackgroundFillIndeterminatePressed CheckBoxCheckBackgroundStrokeCheckedPressed "
            + "CheckBoxCheckBackgroundStrokeIndeterminatePressed GridViewItemCheckBoxSelectedPressedBrush "
            + "GridViewItemSelectedPressedBorderBrush ListViewItemCheckBoxSelectedPressedBrush "
            + "RadioButtonOuterEllipseCheckedFillPressed RadioButtonOuterEllipseCheckedStrokePressed "
            + "SliderThumbBackgroundPressed SliderTrackValueFillPressed ToggleButtonBackgroundCheckedPressed "
            + "ToggleSwitchFillOnPressed ToggleSwitchStrokeOnPressed"),
        ("AccentTextFillColorDisabledBrush", "HyperlinkButtonForegroundDisabled"),
        ("AccentTextFillColorPrimaryBrush", "HyperlinkButtonForeground"),
        ("AccentTextFillColorSecondaryBrush", "HyperlinkButtonForegroundPointerOver"),
        ("AccentTextFillColorTertiaryBrush", "HyperlinkButtonForegroundPressed"),
        ("AcrylicInAppFillColorDefaultBrush", "ComboBoxDropDownBackground"),
        ("CircleElevationBorderBrush",
            "RadioButtonCheckGlyphStroke RadioButtonCheckGlyphStrokeDisabled "
            + "RadioButtonCheckGlyphStrokePointerOver RadioButtonCheckGlyphStrokePressed ToggleSwitchKnobStrokeOn"),
        ("ControlAltFillColorDisabledBrush",
            "CheckBoxCheckBackgroundFillUncheckedDisabled RadioButtonOuterEllipseFillDisabled "
            + "ToggleSwitchFillOffDisabled"),
        ("ControlAltFillColorQuarternaryBrush",
            "CheckBoxCheckBackgroundFillUncheckedPressed ComboBoxFocusedDropDownBackgroundPointerPressed "
            + "RadioButtonOuterEllipseFillPressed ToggleSwitchFillOffPressed"),
        ("ControlAltFillColorSecondaryBrush",
            "CheckBoxCheckBackgroundFillUnchecked ListViewItemCheckBoxBrush ListViewItemCheckBoxDisabledBrush "
            + "ListViewItemCheckBoxPointerOverBrush ListViewItemCheckBoxPressedBrush RadioButtonOuterEllipseFill "
            + "ToggleSwitchFillOff"),
        ("ControlAltFillColorTertiaryBrush",
            "CheckBoxCheckBackgroundFillUncheckedPointerOver RadioButtonOuterEllipseFillPointerOver "
            + "ToggleSwitchFillOffPointerOver"),
        ("ControlElevationBorderBrush",
            "ButtonBorderBrush ButtonBorderBrushPointerOver ComboBoxBorderBrush ComboBoxBorderBrushPointerOver "
            + "SliderThumbBorderBrush ToggleButtonBorderBrush ToggleButtonBorderBrushIndeterminate "
            + "ToggleButtonBorderBrushIndeterminatePointerOver ToggleButtonBorderBrushPointerOver"),
        ("ControlFillColorDefaultBrush",
            "ButtonBackground ComboBoxBackground ComboBoxBackgroundFocused TextControlBackground "
            + "ToggleButtonBackground ToggleButtonBackgroundIndeterminate"),
        ("ControlFillColorDisabledBrush",
            "ButtonBackgroundDisabled ComboBoxBackgroundDisabled NavigationViewButtonBackgroundDisabled "
            + "TextControlBackgroundDisabled ToggleButtonBackgroundDisabled "
            + "ToggleButtonBackgroundIndeterminateDisabled"),
        ("ControlFillColorInputActiveBrush", "SliderInlineTickBarFill TextControlBackgroundFocused"),
        ("ControlFillColorSecondaryBrush",
            "ButtonBackgroundPointerOver ComboBoxBackgroundPointerOver TextControlBackgroundPointerOver "
            + "ToggleButtonBackgroundIndeterminatePointerOver ToggleButtonBackgroundPointerOver"),
        ("ControlFillColorTertiaryBrush",
            "ButtonBackgroundPressed ComboBoxBackgroundPressed ToggleButtonBackgroundIndeterminatePressed "
            + "ToggleButtonBackgroundPressed"),
        ("ControlSolidFillColorDefaultBrush", "GridViewItemSelectedInnerBorderBrush SliderOuterThumbBackground"),
        ("ControlStrokeColorDefaultBrush",
            "ButtonBorderBrushDisabled ButtonBorderBrushPressed ComboBoxBorderBrushDisabled "
            + "ComboBoxBorderBrushPressed ProgressBarBorderBrush TextControlBorderBrushDisabled "
            + "ToggleButtonBorderBrushDisabled ToggleButtonBorderBrushIndeterminateDisabled "
            + "ToggleButtonBorderBrushIndeterminatePressed ToggleButtonBorderBrushPressed"),
        ("ControlStrongFillColorDefaultBrush",
            "ScrollBarButtonArrowForeground ScrollBarPanningThumbBackground ScrollBarThumbBackground "
            + "SliderTickBarFill SliderTrackFill SliderTrackFillPointerOver SliderTrackFillPressed"),
        ("ControlStrongFillColorDisabledBrush",
            "ScrollBarButtonArrowForegroundDisabled ScrollBarPanningThumbBackgroundDisabled "
            + "ScrollBarThumbFillDisabled SliderTickBarFillDisabled SliderTrackFillDisabled"),
        ("ControlStrongStrokeColorDefaultBrush",
            "CheckBoxCheckBackgroundStrokeUnchecked CheckBoxCheckBackgroundStrokeUncheckedPointerOver "
            + "GridViewItemCheckBoxBorderBrush GridViewItemCheckBoxPointerOverBorderBrush "
            + "ListViewItemCheckBoxBorderBrush ListViewItemCheckBoxPointerOverBorderBrush "
            + "ListViewItemCheckBoxPressedBorderBrush RadioButtonOuterEllipseStroke "
            + "RadioButtonOuterEllipseStrokePointerOver ToggleSwitchStrokeOff ToggleSwitchStrokeOffPointerOver "
            + "ToggleSwitchStrokeOffPressed"),
        ("ControlStrongStrokeColorDisabledBrush",
            "CheckBoxCheckBackgroundStrokeCheckedDisabled CheckBoxCheckBackgroundStrokeIndeterminateDisabled "
            + "CheckBoxCheckBackgroundStrokeUncheckedDisabled CheckBoxCheckBackgroundStrokeUncheckedPressed "
            + "GridViewItemCheckBoxDisabledBorderBrush GridViewItemCheckBoxPressedBorderBrush "
            + "ListViewItemCheckBoxDisabledBorderBrush RadioButtonOuterEllipseStrokeDisabled "
            + "RadioButtonOuterEllipseStrokePressed ToggleSwitchStrokeOffDisabled"),
        ("DividerStrokeColorDefaultBrush", "NavigationViewItemSeparatorForeground"),
        ("FocusStrokeColorOuterBrush",
            "ComboBoxBackgroundBorderBrushFocused GridViewItemFocusBorderBrush "
            + "GridViewItemFocusVisualPrimaryBrush ListViewItemFocusBorderBrush ListViewItemFocusVisualPrimaryBrush"),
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
            + "ListViewItemBackgroundSelectedPressed NavigationViewButtonBackgroundPointerOver "
            + "NavigationViewItemBackgroundPointerOver NavigationViewItemBackgroundSelected "
            + "NavigationViewItemBackgroundSelectedPressed TextControlButtonBackgroundPointerOver"),
        ("SubtleFillColorTertiaryBrush",
            "ComboBoxDropDownBackgroundPointerPressed ComboBoxItemBackgroundPressed "
            + "ComboBoxItemBackgroundSelectedPointerOver ComboBoxItemBackgroundSelectedUnfocused "
            + "ComboBoxItemBorderBrushPressed ComboBoxItemBorderBrushSelectedPointerOver "
            + "GridViewItemBackgroundPressed GridViewItemBackgroundSelected "
            + "GridViewItemBackgroundSelectedPointerOver HyperlinkButtonBackgroundPressed "
            + "ListViewItemBackgroundPressed ListViewItemBackgroundSelectedPointerOver ListViewItemBorderBackground "
            + "NavigationViewButtonBackgroundPressed NavigationViewItemBackgroundPressed "
            + "NavigationViewItemBackgroundSelectedPointerOver TextControlButtonBackgroundPressed"),
        ("SurfaceStrokeColorFlyoutBrush", "ComboBoxDropDownBorderBrush"),
        ("TextFillColorDisabledBrush",
            "ButtonForegroundDisabled CheckBoxForegroundCheckedDisabled CheckBoxForegroundIndeterminateDisabled "
            + "CheckBoxForegroundUncheckedDisabled ComboBoxDropDownGlyphForegroundDisabled "
            + "ComboBoxForegroundDisabled ComboBoxHeaderForegroundDisabled ComboBoxItemForegroundDisabled "
            + "ComboBoxItemForegroundSelectedDisabled ComboBoxPlaceHolderForegroundDisabled "
            + "NavigationViewButtonForegroundDisabled RadioButtonForegroundDisabled "
            + "RadioButtonsHeaderForegroundDisabled SliderHeaderForegroundDisabled ToggleButtonForegroundDisabled "
            + "ToggleButtonForegroundIndeterminateDisabled ToggleSwitchContentForegroundDisabled "
            + "ToggleSwitchHeaderForegroundDisabled ToggleSwitchKnobFillOffDisabled"),
        ("TextFillColorPrimaryBrush",
            "ButtonForeground ButtonForegroundPointerOver CheckBoxForegroundChecked "
            + "CheckBoxForegroundCheckedPointerOver CheckBoxForegroundCheckedPressed "
            + "CheckBoxForegroundIndeterminate CheckBoxForegroundIndeterminatePointerOver "
            + "CheckBoxForegroundIndeterminatePressed CheckBoxForegroundUnchecked "
            + "CheckBoxForegroundUncheckedPointerOver CheckBoxForegroundUncheckedPressed ComboBoxDropDownForeground "
            + "ComboBoxForeground ComboBoxForegroundFocused ComboBoxForegroundFocusedPressed "
            + "ComboBoxForegroundPointerOver ComboBoxHeaderForeground ComboBoxItemForeground "
            + "ComboBoxItemForegroundPointerOver ComboBoxItemForegroundSelected "
            + "ComboBoxItemForegroundSelectedPointerOver ComboBoxItemForegroundSelectedUnfocused "
            + "GridViewItemFocusSecondaryBorderBrush GridViewItemForeground GridViewItemForegroundSelected "
            + "ListViewItemFocusSecondaryBorderBrush ListViewItemForeground ListViewItemForegroundPointerOver "
            + "ListViewItemForegroundPressed ListViewItemForegroundSelected "
            + "ListViewItemForegroundSelectedPointerOver ListViewItemForegroundSelectedPressed "
            + "NavigationViewButtonForegroundPointerOver NavigationViewItemForeground "
            + "NavigationViewItemForegroundPointerOver NavigationViewItemForegroundSelected "
            + "NavigationViewItemForegroundSelectedPointerOver RadioButtonForeground "
            + "RadioButtonForegroundPointerOver RadioButtonForegroundPressed RadioButtonsHeaderForeground "
            + "SliderHeaderForeground TextControlForeground TextControlForegroundFocused "
            + "TextControlForegroundPointerOver ToggleButtonForeground ToggleButtonForegroundIndeterminate "
            + "ToggleButtonForegroundIndeterminatePointerOver ToggleButtonForegroundPointerOver "
            + "ToggleSwitchContentForeground ToggleSwitchHeaderForeground"),
        ("TextFillColorSecondaryBrush",
            "ButtonForegroundPressed ComboBoxDropDownGlyphForeground ComboBoxDropDownGlyphForegroundFocused "
            + "ComboBoxEditableDropDownGlyphForeground ComboBoxForegroundPressed ComboBoxItemForegroundPressed "
            + "ComboBoxItemForegroundSelectedPressed ComboBoxPlaceHolderForeground "
            + "ComboBoxPlaceHolderForegroundFocused ComboBoxPlaceHolderForegroundFocusedPressed "
            + "ComboBoxPlaceHolderForegroundPointerOver GridViewItemForegroundPointerOver "
            + "NavigationViewButtonForegroundPressed NavigationViewItemForegroundPressed "
            + "NavigationViewItemForegroundSelectedPressed NavigationViewItemHeaderForeground "
            + "ScrollBarButtonArrowForegroundPointerOver ScrollBarButtonArrowForegroundPressed "
            + "TextControlButtonForeground TextControlButtonForegroundPointerOver "
            + "ToggleButtonForegroundIndeterminatePressed ToggleButtonForegroundPressed ToggleSwitchKnobFillOff "
            + "ToggleSwitchKnobFillOffPointerOver ToggleSwitchKnobFillOffPressed"),
        ("TextFillColorTertiaryBrush", "ComboBoxPlaceHolderForegroundPressed TextControlButtonForegroundPressed"),
        ("TextOnAccentFillColorDisabledBrush",
            "AccentButtonForegroundDisabled CheckBoxCheckGlyphForegroundCheckedDisabled "
            + "CheckBoxCheckGlyphForegroundIndeterminateDisabled CheckBoxCheckGlyphForegroundUncheckedDisabled "
            + "GridViewItemCheckDisabledBrush ListViewItemCheckDisabledBrush ToggleSwitchKnobFillOnDisabled"),
        ("TextOnAccentFillColorPrimaryBrush",
            "AccentButtonForeground AccentButtonForegroundPointerOver CheckBoxCheckGlyphForegroundChecked "
            + "CheckBoxCheckGlyphForegroundCheckedPointerOver CheckBoxCheckGlyphForegroundIndeterminate "
            + "CheckBoxCheckGlyphForegroundIndeterminatePointerOver CheckBoxCheckGlyphForegroundUnchecked "
            + "CheckBoxCheckGlyphForegroundUncheckedPointerOver CheckBoxCheckGlyphForegroundUncheckedPressed "
            + "GridViewItemCheckBrush GridViewItemDragForeground ListViewItemCheckBrush ListViewItemDragForeground "
            + "ListViewItemMultiArrangeOverlayTextBorder RadioButtonCheckGlyphFill "
            + "RadioButtonCheckGlyphFillDisabled RadioButtonCheckGlyphFillPointerOver "
            + "RadioButtonCheckGlyphFillPressed ToggleButtonForegroundChecked "
            + "ToggleButtonForegroundCheckedPointerOver ToggleSwitchKnobFillOn ToggleSwitchKnobFillOnPointerOver "
            + "ToggleSwitchKnobFillOnPressed"),
        ("TextOnAccentFillColorSecondaryBrush",
            "AccentButtonForegroundPressed CheckBoxCheckGlyphForegroundCheckedPressed "
            + "CheckBoxCheckGlyphForegroundIndeterminatePressed GridViewItemCheckPressedBrush "
            + "ListViewItemCheckPressedBrush ToggleButtonForegroundCheckedPressed"),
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
    }
}
