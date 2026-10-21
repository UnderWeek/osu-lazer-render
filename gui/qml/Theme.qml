pragma Singleton
import QtQuick

// Material 3 palette seeded from osu! pink (#FF66AA). 8dp grid.
QtObject {
    property bool dark: true

    readonly property color seed: "#FF66AA"
    readonly property color primary: dark ? "#FFB0CF" : "#B3205F"
    readonly property color fgPrimary: dark ? "#5E1138" : "#FFFFFF"
    readonly property color primaryContainer: dark ? "#7B2950" : "#FFD9E5"
    readonly property color fgPrimaryContainer: dark ? "#FFD9E5" : "#3E001E"
    readonly property color secondaryContainer: dark ? "#5A3F49" : "#FFD9E3"
    readonly property color fgSecondaryContainer: dark ? "#FFD9E3" : "#2B151C"
    readonly property color tonal: secondaryContainer
    readonly property color background: dark ? "#181316" : "#FFF8F9"
    readonly property color bar: dark ? "#181316" : "#FFF8F9"
    readonly property color card: dark ? "#241E22" : "#F9EEF1"
    readonly property color cardHigh: dark ? "#2E272C" : "#F1E3E8"
    readonly property color fgSurface: dark ? "#ECDFE3" : "#201A1C"
    readonly property color fgSurfaceVariant: dark ? "#D4C2C9" : "#51434A"
    readonly property color outline: dark ? "#4F4147" : "#D7C1C9"
    readonly property color error: dark ? "#FFB4AB" : "#BA1A1A"
    readonly property color errorContainer: dark ? "#93000A" : "#FFDAD6"
    readonly property color success: dark ? "#9ED8A6" : "#1B6B35"
    readonly property color snack: dark ? "#ECDFE3" : "#352F32"
    readonly property color fgSnack: dark ? "#352F32" : "#F8EEF1"

    readonly property int radiusCard: 16
    readonly property int radiusChip: 8
    readonly property int gap: 16
}
