// Draws the app icon (an orange tile with a download arrow) into an .iconset folder for iconutil.
// Usage: make-icon <output.iconset>
import AppKit

guard CommandLine.arguments.count == 2 else {
    FileHandle.standardError.write(Data("usage: make-icon <output.iconset>\n".utf8))
    exit(2)
}
let outputFolder = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)

func renderIcon(pixels: Int) -> Data? {
    guard let bitmap = NSBitmapImageRep(
        bitmapDataPlanes: nil, pixelsWide: pixels, pixelsHigh: pixels, bitsPerSample: 8,
        samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB,
        bytesPerRow: 0, bitsPerPixel: 0
    ) else { return nil }

    NSGraphicsContext.saveGraphicsState()
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: bitmap)

    let size = CGFloat(pixels)
    let tile = NSRect(x: size * 0.1, y: size * 0.1, width: size * 0.8, height: size * 0.8)
    let tilePath = NSBezierPath(roundedRect: tile, xRadius: tile.width * 0.225, yRadius: tile.width * 0.225)
    let gradient = NSGradient(
        starting: NSColor(calibratedRed: 1.0, green: 0.60, blue: 0.15, alpha: 1),
        ending: NSColor(calibratedRed: 1.0, green: 0.33, blue: 0.0, alpha: 1)
    )
    gradient?.draw(in: tilePath, angle: -90)

    NSColor.white.setFill()
    let unit = tile.width
    let centerX = tile.midX
    // Arrow shaft and head.
    NSBezierPath(rect: NSRect(x: centerX - unit * 0.07, y: tile.minY + unit * 0.42, width: unit * 0.14, height: unit * 0.36)).fill()
    let head = NSBezierPath()
    head.move(to: NSPoint(x: centerX - unit * 0.22, y: tile.minY + unit * 0.46))
    head.line(to: NSPoint(x: centerX + unit * 0.22, y: tile.minY + unit * 0.46))
    head.line(to: NSPoint(x: centerX, y: tile.minY + unit * 0.22))
    head.close()
    head.fill()
    // Tray.
    NSBezierPath(roundedRect: NSRect(x: tile.minX + unit * 0.2, y: tile.minY + unit * 0.12, width: unit * 0.6, height: unit * 0.06),
                 xRadius: unit * 0.03, yRadius: unit * 0.03).fill()

    NSGraphicsContext.restoreGraphicsState()
    return bitmap.representation(using: .png, properties: [:])
}

let variants: [(name: String, pixels: Int)] = [
    ("icon_16x16", 16), ("icon_16x16@2x", 32), ("icon_32x32", 32), ("icon_32x32@2x", 64),
    ("icon_128x128", 128), ("icon_128x128@2x", 256), ("icon_256x256", 256), ("icon_256x256@2x", 512),
    ("icon_512x512", 512), ("icon_512x512@2x", 1024),
]

do {
    try FileManager.default.createDirectory(at: outputFolder, withIntermediateDirectories: true)
    for variant in variants {
        guard let png = renderIcon(pixels: variant.pixels) else {
            FileHandle.standardError.write(Data("could not render \(variant.name)\n".utf8))
            exit(1)
        }
        try png.write(to: outputFolder.appendingPathComponent("\(variant.name).png"))
    }
} catch {
    FileHandle.standardError.write(Data("\(error)\n".utf8))
    exit(1)
}
