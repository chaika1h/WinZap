using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace WinZap;

/// <summary>
/// WinUI names the colours of its controls' parts ("ComboBoxBackground"), and
/// each name stands for one of the theme's colours. In a running app those
/// names keep to the theme WinZap started in: after a switch to dark, a drop-
/// down list stayed white and a check box's words black. So the names are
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
            + "ComboBoxItemPillFillBrush RadioButtonOuterEllipseCheckedFill RadioButtonOuterEllipseCheckedStroke "
            + "SliderThumbBackground SliderTrackValueFill ToggleSwitchFillOn ToggleSwitchStrokeOn"),
        ("AccentFillColorDisabledBrush",
            "AccentButtonBackgroundDisabled CheckBoxCheckBackgroundFillCheckedDisabled "
            + "CheckBoxCheckBackgroundFillIndeterminateDisabled RadioButtonOuterEllipseCheckedFillDisabled "
            + "RadioButtonOuterEllipseCheckedStrokeDisabled SliderThumbBackgroundDisabled SliderTrackValueFillDisabled "
            + "ToggleSwitchFillOnDisabled ToggleSwitchStrokeOnDisabled"),
        ("AccentFillColorSecondaryBrush",
            "AccentButtonBackgroundPointerOver CheckBoxCheckBackgroundFillCheckedPointerOver "
            + "CheckBoxCheckBackgroundFillIndeterminatePointerOver CheckBoxCheckBackgroundStrokeCheckedPointerOver "
            + "CheckBoxCheckBackgroundStrokeIndeterminatePointerOver RadioButtonOuterEllipseCheckedFillPointerOver "
            + "RadioButtonOuterEllipseCheckedStrokePointerOver SliderThumbBackgroundPointerOver "
            + "SliderTrackValueFillPointerOver ToggleSwitchFillOnPointerOver ToggleSwitchStrokeOnPointerOver"),
        ("AccentFillColorTertiaryBrush",
            "AccentButtonBackgroundPressed CheckBoxCheckBackgroundFillCheckedPressed "
            + "CheckBoxCheckBackgroundFillIndeterminatePressed CheckBoxCheckBackgroundStrokeCheckedPressed "
            + "CheckBoxCheckBackgroundStrokeIndeterminatePressed RadioButtonOuterEllipseCheckedFillPressed "
            + "RadioButtonOuterEllipseCheckedStrokePressed SliderThumbBackgroundPressed SliderTrackValueFillPressed "
            + "ToggleSwitchFillOnPressed ToggleSwitchStrokeOnPressed"),
        ("AccentTextFillColorDisabledBrush", "HyperlinkButtonForegroundDisabled"),
        ("AccentTextFillColorPrimaryBrush", "HyperlinkButtonForeground"),
        ("AccentTextFillColorSecondaryBrush", "HyperlinkButtonForegroundPointerOver"),
        ("AccentTextFillColorTertiaryBrush", "HyperlinkButtonForegroundPressed"),
        ("AcrylicInAppFillColorDefaultBrush", "ComboBoxDropDownBackground"),
        ("ControlAltFillColorDisabledBrush",
            "CheckBoxCheckBackgroundFillUncheckedDisabled RadioButtonOuterEllipseFillDisabled "
            + "ToggleSwitchFillOffDisabled"),
        ("ControlAltFillColorQuarternaryBrush",
            "CheckBoxCheckBackgroundFillUncheckedPressed ComboBoxFocusedDropDownBackgroundPointerPressed "
            + "RadioButtonOuterEllipseFillPressed ToggleSwitchFillOffPressed"),
        ("ControlAltFillColorSecondaryBrush", "CheckBoxCheckBackgroundFillUnchecked RadioButtonOuterEllipseFill ToggleSwitchFillOff"),
        ("ControlAltFillColorTertiaryBrush",
            "CheckBoxCheckBackgroundFillUncheckedPointerOver RadioButtonOuterEllipseFillPointerOver "
            + "ToggleSwitchFillOffPointerOver"),
        ("ControlFillColorDefaultBrush", "ButtonBackground ComboBoxBackground ComboBoxBackgroundFocused"),
        ("ControlFillColorDisabledBrush", "ButtonBackgroundDisabled ComboBoxBackgroundDisabled"),
        ("ControlFillColorInputActiveBrush", "SliderInlineTickBarFill"),
        ("ControlFillColorSecondaryBrush", "ButtonBackgroundPointerOver ComboBoxBackgroundPointerOver"),
        ("ControlFillColorTertiaryBrush", "ButtonBackgroundPressed ComboBoxBackgroundPressed"),
        ("ControlSolidFillColorDefaultBrush", "SliderOuterThumbBackground"),
        ("CircleElevationBorderBrush",
            "RadioButtonCheckGlyphStroke RadioButtonCheckGlyphStrokeDisabled RadioButtonCheckGlyphStrokePointerOver "
            + "RadioButtonCheckGlyphStrokePressed ToggleSwitchKnobStrokeOn"),
        ("ControlElevationBorderBrush",
            "ButtonBorderBrush ButtonBorderBrushPointerOver ComboBoxBorderBrush ComboBoxBorderBrushPointerOver "
            + "SliderThumbBorderBrush"),
        ("ControlStrokeColorDefaultBrush",
            "ButtonBorderBrushDisabled ButtonBorderBrushPressed ComboBoxBorderBrushDisabled ComboBoxBorderBrushPressed"),
        ("ControlStrongFillColorDefaultBrush", "SliderTickBarFill SliderTrackFill SliderTrackFillPointerOver SliderTrackFillPressed"),
        ("ControlStrongFillColorDisabledBrush", "SliderTickBarFillDisabled SliderTrackFillDisabled"),
        ("ControlStrongStrokeColorDefaultBrush",
            "CheckBoxCheckBackgroundStrokeUnchecked CheckBoxCheckBackgroundStrokeUncheckedPointerOver "
            + "RadioButtonOuterEllipseStroke RadioButtonOuterEllipseStrokePointerOver ToggleSwitchStrokeOff "
            + "ToggleSwitchStrokeOffPointerOver ToggleSwitchStrokeOffPressed"),
        ("ControlStrongStrokeColorDisabledBrush",
            "CheckBoxCheckBackgroundStrokeCheckedDisabled CheckBoxCheckBackgroundStrokeIndeterminateDisabled "
            + "CheckBoxCheckBackgroundStrokeUncheckedDisabled CheckBoxCheckBackgroundStrokeUncheckedPressed "
            + "RadioButtonOuterEllipseStrokeDisabled RadioButtonOuterEllipseStrokePressed ToggleSwitchStrokeOffDisabled"),
        ("FocusStrokeColorOuterBrush", "ComboBoxBackgroundBorderBrushFocused"),
        ("SubtleFillColorDisabledBrush", "ComboBoxItemBackgroundDisabled ComboBoxItemBorderBrushDisabled HyperlinkButtonBackgroundDisabled"),
        ("SubtleFillColorSecondaryBrush",
            "ComboBoxDropDownBackgroundPointerOver ComboBoxItemBackgroundPointerOver ComboBoxItemBackgroundSelected "
            + "ComboBoxItemBackgroundSelectedDisabled ComboBoxItemBackgroundSelectedPressed "
            + "ComboBoxItemBorderBrushPointerOver ComboBoxItemBorderBrushSelected "
            + "ComboBoxItemBorderBrushSelectedDisabled ComboBoxItemBorderBrushSelectedPressed "
            + "HyperlinkButtonBackgroundPointerOver"),
        ("SubtleFillColorTertiaryBrush",
            "ComboBoxDropDownBackgroundPointerPressed ComboBoxItemBackgroundPressed "
            + "ComboBoxItemBackgroundSelectedPointerOver ComboBoxItemBackgroundSelectedUnfocused "
            + "ComboBoxItemBorderBrushPressed ComboBoxItemBorderBrushSelectedPointerOver "
            + "HyperlinkButtonBackgroundPressed"),
        ("SurfaceStrokeColorFlyoutBrush", "ComboBoxDropDownBorderBrush"),
        ("TextFillColorDisabledBrush",
            "ButtonForegroundDisabled CheckBoxForegroundCheckedDisabled CheckBoxForegroundIndeterminateDisabled "
            + "CheckBoxForegroundUncheckedDisabled ComboBoxDropDownGlyphForegroundDisabled ComboBoxForegroundDisabled "
            + "ComboBoxHeaderForegroundDisabled ComboBoxItemForegroundDisabled ComboBoxItemForegroundSelectedDisabled "
            + "ComboBoxPlaceHolderForegroundDisabled RadioButtonForegroundDisabled RadioButtonsHeaderForegroundDisabled "
            + "SliderHeaderForegroundDisabled ToggleSwitchContentForegroundDisabled "
            + "ToggleSwitchHeaderForegroundDisabled ToggleSwitchKnobFillOffDisabled"),
        ("TextFillColorPrimaryBrush",
            "ButtonForeground ButtonForegroundPointerOver CheckBoxForegroundChecked "
            + "CheckBoxForegroundCheckedPointerOver CheckBoxForegroundCheckedPressed CheckBoxForegroundIndeterminate "
            + "CheckBoxForegroundIndeterminatePointerOver CheckBoxForegroundIndeterminatePressed "
            + "CheckBoxForegroundUnchecked CheckBoxForegroundUncheckedPointerOver CheckBoxForegroundUncheckedPressed "
            + "ComboBoxDropDownForeground ComboBoxForeground ComboBoxForegroundFocused ComboBoxForegroundFocusedPressed "
            + "ComboBoxForegroundPointerOver ComboBoxHeaderForeground ComboBoxItemForeground "
            + "ComboBoxItemForegroundPointerOver ComboBoxItemForegroundSelected "
            + "ComboBoxItemForegroundSelectedPointerOver ComboBoxItemForegroundSelectedUnfocused RadioButtonForeground "
            + "RadioButtonForegroundPointerOver RadioButtonForegroundPressed RadioButtonsHeaderForeground "
            + "SliderHeaderForeground ToggleSwitchContentForeground ToggleSwitchHeaderForeground"),
        ("TextFillColorSecondaryBrush",
            "ButtonForegroundPressed ComboBoxDropDownGlyphForeground ComboBoxDropDownGlyphForegroundFocused "
            + "ComboBoxEditableDropDownGlyphForeground ComboBoxForegroundPressed ComboBoxItemForegroundPressed "
            + "ComboBoxItemForegroundSelectedPressed ComboBoxPlaceHolderForeground ComboBoxPlaceHolderForegroundFocused "
            + "ComboBoxPlaceHolderForegroundFocusedPressed ComboBoxPlaceHolderForegroundPointerOver "
            + "ToggleSwitchKnobFillOff ToggleSwitchKnobFillOffPointerOver ToggleSwitchKnobFillOffPressed"),
        ("TextFillColorTertiaryBrush", "ComboBoxPlaceHolderForegroundPressed"),
        ("TextOnAccentFillColorDisabledBrush",
            "AccentButtonForegroundDisabled CheckBoxCheckGlyphForegroundCheckedDisabled "
            + "CheckBoxCheckGlyphForegroundIndeterminateDisabled CheckBoxCheckGlyphForegroundUncheckedDisabled "
            + "ToggleSwitchKnobFillOnDisabled"),
        ("TextOnAccentFillColorPrimaryBrush",
            "AccentButtonForeground AccentButtonForegroundPointerOver CheckBoxCheckGlyphForegroundChecked "
            + "CheckBoxCheckGlyphForegroundCheckedPointerOver CheckBoxCheckGlyphForegroundIndeterminate "
            + "CheckBoxCheckGlyphForegroundIndeterminatePointerOver CheckBoxCheckGlyphForegroundUnchecked "
            + "CheckBoxCheckGlyphForegroundUncheckedPointerOver CheckBoxCheckGlyphForegroundUncheckedPressed "
            + "RadioButtonCheckGlyphFill RadioButtonCheckGlyphFillDisabled RadioButtonCheckGlyphFillPointerOver "
            + "RadioButtonCheckGlyphFillPressed ToggleSwitchKnobFillOn ToggleSwitchKnobFillOnPointerOver "
            + "ToggleSwitchKnobFillOnPressed"),
        ("TextOnAccentFillColorSecondaryBrush",
            "AccentButtonForegroundPressed CheckBoxCheckGlyphForegroundCheckedPressed "
            + "CheckBoxCheckGlyphForegroundIndeterminatePressed"),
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
