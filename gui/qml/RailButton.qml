import QtQuick
import QtQuick.Controls

// MD3 navigation rail destination: icon in a pill + label.
Item {
    id: root
    property string glyph
    property string label
    property bool selected: false
    signal clicked

    implicitWidth: 80
    implicitHeight: 72

    Rectangle {
        id: pill
        width: 56; height: 32; radius: 16
        anchors { horizontalCenter: parent.horizontalCenter; top: parent.top; topMargin: 4 }
        color: root.selected ? Theme.secondaryContainer : (ma.containsMouse ? Qt.alpha(Theme.fgSurface, 0.08) : "transparent")
        Behavior on color { ColorAnimation { duration: 150 } }
        MIcon {
            anchors.centerIn: parent
            text: root.glyph
            size: 24
            color: root.selected ? Theme.fgSecondaryContainer : Theme.fgSurfaceVariant
        }
    }
    Label {
        anchors { horizontalCenter: parent.horizontalCenter; top: pill.bottom; topMargin: 4 }
        text: root.label
        font.pixelSize: 12
        font.weight: root.selected ? Font.DemiBold : Font.Medium
        color: root.selected ? Theme.fgSurface : Theme.fgSurfaceVariant
    }
    MouseArea { id: ma; anchors.fill: parent; hoverEnabled: true; cursorShape: Qt.PointingHandCursor; onClicked: root.clicked() }
}
