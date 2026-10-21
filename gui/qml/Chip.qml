import QtQuick
import QtQuick.Controls

Rectangle {
    id: root
    property alias text: lbl.text
    property bool tonal: false
    implicitHeight: 32
    implicitWidth: lbl.implicitWidth + 24
    radius: Theme.radiusChip
    color: tonal ? Theme.primaryContainer : "transparent"
    border.width: tonal ? 0 : 1
    border.color: Theme.outline
    Label {
        id: lbl
        anchors.centerIn: parent
        font.pixelSize: 13
        font.weight: Font.Medium
        color: root.tonal ? Theme.fgPrimaryContainer : Theme.fgSurfaceVariant
    }
}
