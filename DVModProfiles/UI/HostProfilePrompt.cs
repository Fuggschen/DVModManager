using DV.UIFramework;
using DVModProfiles.Profiles;
using TMPro;
using UnityEngine;

namespace DVModProfiles.UI;

internal static class HostProfilePrompt
{
    // How small the text may shrink to fit, relative to the popup's usual size
    private const float MIN_FONT_SCALE = 0.6f;

    public const string CHOICES =
        "Always: use the host's every time you join.\n" +
        "Once: copy them into a local profile.\n" +
        "Never: keep your own local profile.";

    public static Popup Show(PopupManager pm, Popup prefab, string text, Action<HostProfileChoice> answered)
    {
        var keys = new PopupLocalizationKeys
        {
            labelKey = text,
            positiveKey = "Always",
            negativeKey = "Once",
            abortionKey = "Never",
        };

        Popup popup = pm.ShowPopup(prefab, keys, keepLiteralData: true);
        popup.allowEnterKey = false;
        popup.allowEscapeKey = false;
        FitLabel(popup);

        popup.Closed += result => answered(result.closedBy switch
        {
            PopupClosedByAction.Positive => HostProfileChoice.Always,
            PopupClosedByAction.Negative => HostProfileChoice.Once,
            _ => HostProfileChoice.Never,
        });

        return popup;
    }

    private static void FitLabel(Popup popup)
    {
        TextMeshProUGUI? label = popup.labelTMPro;
        if (label == null)
        {
            return;
        }

        float size = label.enableAutoSizing ? label.fontSizeMax : label.fontSize;
        float min = size * MIN_FONT_SCALE;
        if (label.enableAutoSizing)
        {
            min = Mathf.Min(min, label.fontSizeMin);
        }

        label.fontSizeMax = size;
        label.fontSizeMin = min;
        label.enableAutoSizing = true;
    }
}
