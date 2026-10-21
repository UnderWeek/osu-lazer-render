import QtQuick
import QtQuick.Controls
import QtQuick.Layouts

Rectangle {
    id: root
    default property alias content: body.data
    property string title: ""
    property string subtitle: ""
    property int padding: 16
    property alias headerItems: headerRow.data

    radius: Theme.radiusCard
    color: Theme.card
    border.color: Theme.outline
    border.width: 1
    implicitHeight: col.implicitHeight + padding * 2
    Layout.fillWidth: true

    ColumnLayout {
        id: col
        anchors { left: parent.left; right: parent.right; top: parent.top; margins: root.padding }
        spacing: 16

        RowLayout {
            id: headerRow
            visible: root.title !== ""
            spacing: 8
            Label { text: root.title; font.pixelSize: 18; font.weight: Font.Medium; color: Theme.fgSurface }
            Label {
                visible: root.subtitle !== ""
                Layout.fillWidth: true
                Layout.alignment: Qt.AlignBaseline
                text: root.subtitle
                font.pixelSize: 12
                color: Theme.fgSurfaceVariant
                wrapMode: Text.WordWrap
            }
            Item { Layout.fillWidth: true }
        }

        ColumnLayout {
            id: body
            Layout.fillWidth: true
            spacing: 8
        }
    }
}
