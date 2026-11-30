// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once

#include <QCoreApplication>
#include <QDataStream>
#include <QFile>
#include <QJsonDocument>
#include <QJsonObject>

#include <algorithm>
#include <iostream>
#include <span>
#include <stdexcept>

namespace WorkerIO {
inline constexpr int sampleRate = 12'000;
inline void wavTag(QDataStream& stream, const char* tag) { stream.writeRawData(tag, 4); }

inline void writeWav(const QString& path, std::span<const qint16> samples)
{
    QFile output(path);
    if (!output.open(QIODevice::WriteOnly | QIODevice::NewOnly))
        throw std::runtime_error("Choose a new WAV file path.");
    QDataStream stream(&output);
    stream.setByteOrder(QDataStream::LittleEndian);
    const auto bytes = quint32(samples.size() * sizeof(qint16));
    wavTag(stream, "RIFF"); stream << quint32(36 + bytes); wavTag(stream, "WAVE");
    wavTag(stream, "fmt "); stream << quint32(16) << quint16(1) << quint16(1)
        << quint32(sampleRate) << quint32(sampleRate * 2) << quint16(2) << quint16(16);
    wavTag(stream, "data"); stream << bytes;
    for (auto value : samples) stream << value;
    if (stream.status() != QDataStream::Ok || !output.flush())
        throw std::runtime_error("Writing the WAV file failed.");
}

inline int readWav(const QString& path, std::span<qint16> samples)
{
    QFile input(path);
    if (!input.open(QIODevice::ReadOnly) || input.size() > 2 * static_cast<qint64>(samples.size()) + 65'536 ||
        input.read(4) != "RIFF" || !input.seek(8) || input.read(4) != "WAVE")
        throw std::invalid_argument("Choose a RIFF WAV file with at most 60 seconds of 12 kHz mono PCM16.");
    QDataStream stream(&input);
    stream.setByteOrder(QDataStream::LittleEndian);
    bool compatible = false;
    while (input.bytesAvailable() >= 8) {
        const auto tag = input.read(4);
        quint32 bytes = 0;
        stream >> bytes;
        const qint64 start = input.pos();
        if (bytes > input.bytesAvailable()) break;
        if (tag == "fmt " && bytes >= 16) {
            quint16 codec, channels, block, bits;
            quint32 rate, byteRate;
            stream >> codec >> channels >> rate >> byteRate >> block >> bits;
            compatible = codec == 1 && channels == 1 && rate == sampleRate && block == 2 && bits == 16;
        }
        if (tag == "data" && compatible && bytes > 0 && bytes % 2 == 0 && bytes / 2 <= static_cast<qint64>(samples.size())) {
            const int count = int(bytes / 2);
            std::ranges::fill(samples, 0);
            for (int i = 0; i < count; ++i) stream >> samples[i];
            if (stream.status() == QDataStream::Ok) return count;
            break;
        }
        if (!input.seek(start + bytes + (bytes & 1))) break;
    }
    throw std::invalid_argument("WAV audio must be 12 kHz mono PCM16.");
}

template<class Handle>
int runWorker(int argc, char** argv, Handle handle)
{
    QCoreApplication app(argc, argv);
    QFile input;
    if (!input.open(stdin, QIODevice::ReadOnly)) return 1;
    while (true) {
        const auto line = input.readLine(8192);
        if (line.isEmpty()) break;
        if (!line.endsWith('\n')) return 2;
        const auto request = QJsonDocument::fromJson(line).object();
        QJsonObject response{{"id", request.value("id")}, {"protocol", 1}};
        try {
            if (!request.value("id").isString() || !request.contains("operation"))
                throw std::invalid_argument("Expected a JSON request with an ID and operation.");
            response.insert("result", handle(request));
        } catch (const std::exception& error) {
            response.insert("error", QString::fromUtf8(error.what()));
        }
        std::cout << QJsonDocument(response).toJson(QJsonDocument::Compact).constData() << std::endl;
    }
    return 0;
}

} // namespace WorkerIO
