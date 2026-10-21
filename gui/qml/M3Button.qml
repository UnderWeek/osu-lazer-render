import QtQuick
import QtQuick.Controls
import QtQuick.Layouts

// Material 3 button (filled / tonal / outlined / text) drawn without graphical effects so it renders identically on every backend.
// Optional leading icon (code point from Icons). Icon-only when text is empty.
Button {
    id: control
    property string variant: "filled"
    property string icon_: ""      // glyph from Icons
    property int iconSize: 20
    readonly property color fg: !enabled ? Qt.alpha(Theme.fgSurface, 0.38)
        : variant === "filled" ? Theme.fgPrimary
        : variant === "tonal" ? Theme.fgSecondaryContainer
        : variant === "icon" ? Theme.fgSurfaceVariant
        : Theme.primary
    readonly property color bg: !enabled ? (variant === "text" || variant === "outlined" || variant === "icon" ? "transparent" : Qt.alpha(Theme.fgSurface, 0.12))
        : variant === "filled" ? Theme.primary
        : variant === "tonal" ? Theme.secondaryContainer
        : "transparent"

    readonly property bool iconOnly: text === "" && icon_ !== ""
    implicitHeight: 40
    implicitWidth: iconOnly ? 40 : Math.max(64, contentItem.implicitWidth + leftPadding + rightPadding)
    leftPadding: iconOnly ? 0 : (variant === "text" ? 12 : (icon_ !== "" ? 16 : 24))
    rightPadding: iconOnly ? 0 : (variant === "text" ? 12 : 24)
    topPadding: 0
    bottomPadding: 0
    font.pixelSize: 14
    font.weight: Font.Medium
    hoverEnabled: true

    contentItem: Item {
        implicitWidth: row.implicitWidth
        implicitHeight: row.implicitHeight
        RowLayout {
            id: row
            anchors.centerIn: parent
            spacing: 8
            MIcon { visible: control.icon_ !== ""; text: control.icon_; size: control.iconSize; color: control.fg }
            Label {
                visible: control.text !== ""
                text: control.text
                font: control.font
                color: control.fg
                verticalAlignment: Text.AlignVCenter
            }
        }
    }
    background: Rectangle {
        radius: height / 2
        color: control.bg
        border.width: control.variant === "outlined" ? 1 : 0
        border.color: Theme.outline
        Rectangle {
            anchors.fill: parent
            radius: parent.radius
            color: control.fg
            opacity: !control.enabled ? 0 : control.down ? 0.12 : control.hovered ? 0.08 : 0
        }
    }
    HoverHandler { cursorShape: control.enabled ? Qt.PointingHandCursor : Qt.ArrowCursor }
}
