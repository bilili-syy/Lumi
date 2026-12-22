using UnityEngine;

namespace PhotonVR.UI
{
    public static class UiColor
    {
        public static readonly Color TextPrimary = new Color(.95f, .95f, .96f, 1f);
        public static readonly Color TextSecondary = new Color(.66f, .67f, .70f, .96f);
        public static readonly Color TextDisabled = new Color(.66f, .67f, .70f, .48f);
        public static readonly Color TextOnPrimary = new Color(.09f, .09f, .10f, 1f);

        public static readonly Color Accent = TextPrimary;
        public static readonly Color CoralAccent = new Color(1f, .506f, .439f, 1f);
        public static readonly Color Danger = CoralAccent;
        public static readonly Color Success = new Color(.56f, .88f, .69f, 1f);
        public static readonly Color Warning = new Color(1f, .80f, .48f, 1f);

        public static readonly Color SurfacePanel = new Color(.11f, .11f, .12f, .84f);
        public static readonly Color SurfaceModal = new Color(.14f, .14f, .15f, .88f);
        public static readonly Color SurfaceCard = new Color(.11f, .11f, .12f, .52f);
        public static readonly Color SurfaceBanner = new Color(.11f, .11f, .12f, .90f);
        public static readonly Color SurfaceDanger = new Color(.24f, .14f, .14f, .92f);

        public static readonly Color ButtonNormal = new Color(.96f, .96f, .98f, .10f);
        public static readonly Color ButtonHover = new Color(.96f, .96f, .98f, .21f);
        public static readonly Color ButtonActive = new Color(.96f, .96f, .98f, .34f);
        public static readonly Color TileHover = new Color(.19f, .19f, .20f, .84f);
        public static readonly Color TileActive = new Color(.23f, .23f, .25f, .94f);
        public static readonly Color ButtonDisabled = new Color(.96f, .96f, .98f, .045f);
        public static readonly Color PrimaryNormal = new Color(.89f, .89f, .90f, .96f);
        public static readonly Color PrimaryHover = Color.white;
        public static readonly Color PrimaryActive = new Color(.74f, .74f, .76f, 1f);
        public static readonly Color Rim = new Color(.96f, .96f, .98f, .14f);
        public static readonly Color Divider = new Color(.96f, .96f, .98f, .09f);
        public static readonly Color Outline = new Color(0f, 0f, 0f, .90f);
        public static readonly Color Pointer = WithAlpha(TextPrimary, .58f);
        public static readonly Color Reticle = WithAlpha(Color.white, .96f);

        public static Color WithAlpha(Color color, float alpha)
        {
            color.a = alpha;
            return color;
        }
    }

    public enum UiButtonStyle { Primary, Secondary, Tab, Icon, Close, Tile }

    public readonly struct UiButtonColors
    {
        public readonly Color Normal, Hover, Active, Disabled, LabelNormal, LabelDisabled;

        internal UiButtonColors(Color normal, Color hover, Color active, Color label)
        {
            Normal = normal;
            Hover = hover;
            Active = active;
            Disabled = UiColor.ButtonDisabled;
            LabelNormal = label;
            LabelDisabled = UiColor.TextDisabled;
        }
    }

    public static class SpatialUiTokens
    {
        // Hover follows the pointer. Active persists while a selection is committed.
        public static UiButtonColors Button(UiButtonStyle style)
        {
            switch (style)
            {
                case UiButtonStyle.Primary:
                    return new UiButtonColors(UiColor.PrimaryNormal, UiColor.PrimaryHover, UiColor.PrimaryActive, UiColor.TextOnPrimary);
                case UiButtonStyle.Icon:
                case UiButtonStyle.Tab:
                    return new UiButtonColors(Color.clear, UiColor.Rim, UiColor.ButtonActive, UiColor.TextPrimary);
                case UiButtonStyle.Close:
                    return new UiButtonColors(UiColor.Divider, UiColor.ButtonHover, UiColor.ButtonActive, UiColor.TextPrimary);
                case UiButtonStyle.Tile:
                    return new UiButtonColors(UiColor.SurfaceCard, UiColor.TileHover, UiColor.TileActive, UiColor.TextPrimary);
                case UiButtonStyle.Secondary:
                default:
                    return new UiButtonColors(UiColor.ButtonNormal, UiColor.ButtonHover, UiColor.ButtonActive, UiColor.TextPrimary);
            }
        }
    }

    // World-space text sizes before canvas oversampling, at a reference distance of 2.15 m.
    public static class UiType
    {
        public const int Caption = 24, Body = 28, Subtitle = 32, Title = 36, Display = 44;
        public const int Oversample = 2;

        public static int WorldSize(int size)
        {
            if (size != Caption && size != Body && size != Subtitle && size != Title && size != Display)
                throw new System.ArgumentOutOfRangeException(nameof(size), "Use a UiType size");
            return size * Oversample;
        }
    }

    public static class UiRadius
    {
        public const float Pill = .48f, Control = .42f, Card = .10f, Panel = .08f;
    }

    public static class UiSpace
    {
        public const float XS = .008f, S = .016f, M = .024f, L = .036f, XL = .048f;
    }

    public static class UiHit
    {
        public const float MinW = .084f, MinH = .076f;
    }

    public static class UiLayer
    {
        public const int Screen = 3000, Hud = 3100, Popover = 3110, HudControl = 3120, HudText = 3135;
        public const int ModalStart = 3140, Modal = 3145, ModalControl = 3152, ModalText = 3162;
        public const int Thumbnail = ModalControl + 6, SelectionRim = ModalText - 2, CheckBadge = ModalText - 1;
        public const int Pointer = 3200, Reticle = Pointer + 5;
    }

    public static class UiMotion
    {
        public const float Hover = .12f, Press = .09f;
        public const float ToastMin = 1.6f, ToastDefault = 2.2f, ToastError = 3.2f;
    }

    public readonly struct UiHapticPreset
    {
        public readonly float Amplitude, Duration;
        public UiHapticPreset(float amplitude, float duration) { Amplitude = amplitude; Duration = duration; }
    }

    public static class UiHaptics
    {
        public static readonly UiHapticPreset Hover = new UiHapticPreset(.08f, .016f);
        public static readonly UiHapticPreset Click = new UiHapticPreset(.22f, .028f);
        public static readonly UiHapticPreset Grab = new UiHapticPreset(.16f, .024f);
        public static readonly UiHapticPreset Dismiss = new UiHapticPreset(.12f, .018f);
        public static readonly UiHapticPreset Subtle = new UiHapticPreset(.10f, .016f);
    }

    public static class UiInput
    {
        public const float StickThreshold = .56f, StickRepeat = .28f;
    }
}
