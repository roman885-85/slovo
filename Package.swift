// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "Slovo",
    platforms: [.macOS(.v11)],
    targets: [
        // Декодер вбудованих шрифтів PowerPoint (EOT зі стисненням MTX), libeot, MPL 2.0 — див. Sources/CLibEOT/LICENSE.
        .target(name: "CLibEOT",
                path: "Sources/CLibEOT",
                exclude: ["src/eot2ttf.c", "src/trans_trip.py", "LICENSE", "PATENTS", "README.md"],
                // Старий код libeot не під модулі Clang: заголовки MTXMEM.H і подібні конфліктують зі стандартною бібліотекою SDK.
                // DECOMPRESS_ON — як у Makefile.am самої libeot: без нього декодер MTX не оголошений.
                cSettings: [.headerSearchPath("include/libeot"), .headerSearchPath("src"),
                            .define("DECOMPRESS_ON"), .unsafeFlags(["-fno-modules"])]),
        .target(name: "SlovoCore", dependencies: ["CLibEOT"]),
        .executableTarget(name: "Slovo", dependencies: ["SlovoCore"]),
        .executableTarget(name: "slovo-scan", dependencies: ["SlovoCore"]),
        .testTarget(name: "SlovoCoreTests", dependencies: ["SlovoCore"], path: "Tests/SlovoCoreTests"),
    ]
)
