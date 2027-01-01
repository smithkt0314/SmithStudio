// SCSP parsing is isolated from the desktop process. No game files are opened here.
#include "parsers/ScspParser.hpp"
#include <filesystem>
#include <fstream>
#include <iostream>
#include <vector>
#include <windows.h>

int wmain(int argc, wchar_t** argv) {
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX);
    try {
        if (argc != 3) throw std::runtime_error("Expected input and output paths");
        const std::filesystem::path input(argv[1]), output(argv[2]);
        const auto size = std::filesystem::file_size(input);
        if (size < 106 || size > 64 * 1024 * 1024) throw std::runtime_error("SCSP size out of range");
        std::vector<uint8_t> bytes(static_cast<size_t>(size));
        std::ifstream file(input, std::ios::binary);
        if (!file.read(reinterpret_cast<char*>(bytes.data()), bytes.size())) throw std::runtime_error("Input read failed");
        auto json = ScspParser::ParseToJson(bytes);
        if (!json.contains("bones") || json["bones"].empty()) throw std::runtime_error("SCSP contains no bones");
        auto text = json.dump(); // Large animation libraries must not spend the output budget on whitespace.
        if (text.size() > 64 * 1024 * 1024) throw std::runtime_error("JSON output exceeds 64 MiB");
        std::ofstream result(output, std::ios::binary | std::ios::trunc);
        if (!result.write(text.data(), text.size())) throw std::runtime_error("Output write failed");
        return 0;
    } catch (const std::exception& e) { std::cerr << e.what(); return 1; }
}
