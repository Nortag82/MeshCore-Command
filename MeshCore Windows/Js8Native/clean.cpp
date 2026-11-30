// SPDX-License-Identifier: GPL-3.0-or-later
#include "worker_io.h"
#include "gfsk8modem.h"
#include "DecodedText.h"

#include <QJsonArray>
#include <vector>

namespace {
constexpr auto upstream = "bd6457e0bd4c3a10e74d1c1aaa5e86f67565168a";
constexpr int sampleRate = WorkerIO::sampleRate;
using gfsk8::Submode;

Submode readMode(const QJsonObject& request)
{
    switch (const int value = request.value("mode").toInt(-1); value) {
    case 0: case 1: case 2: case 4: case 8: return static_cast<Submode>(value);
    default: throw std::invalid_argument("Unsupported JS8 mode.");
    }
}

QJsonArray decode(const QJsonObject& request, Submode mode)
{
    const int period = gfsk8::submodeParms(mode).periodSeconds;
    std::vector<qint16> slot(period * sampleRate);
    WorkerIO::readWav(request.value("path").toString(), slot);
    std::vector<std::int16_t> ring(60 * sampleRate);
    std::ranges::copy(slot, ring.end() - slot.size());
    constexpr int masks[] = {1, 2, 4, 0, 8, 0, 0, 0, 16};
    gfsk8::Decoder decoder(masks[static_cast<int>(mode)], 100, 3500);
    QJsonArray frames;
    // A synthetic minute boundary has the same alignment as the completed input slot.
    decoder.decode(ring, 3600, [&](const gfsk8::Decoded& frame) {
        const DecodedText text(frame.message, frame.frameType, frame.submode);
        const auto directed = text.directedMessage();
        frames.append(QJsonObject{
            {"frame", QString::fromStdString(frame.message)}, {"type", frame.frameType},
            {"offsetHz", frame.frequencyHz}, {"snr", frame.snrDb}, {"timeOffsetSeconds", frame.dtSeconds},
            {"text", QString::fromStdString(text.message())},
            {"from", QString::fromStdString(directed.empty() ? text.compoundCall() : directed[0])},
            {"to", directed.size() > 1 ? QString::fromStdString(directed[1]) : QString()},
            {"heartbeat", text.isHeartbeat()}, {"lowConfidence", frame.quality < 0.17f}
        });
    });
    return frames;
}

QJsonObject encodeMessage(const QJsonObject& request, Submode mode)
{
    const int offset = request.value("offsetHz").toInt(-1);
    const auto call = request.value("callsign").toString().toStdString();
    const auto grid = request.value("grid").toString().toStdString();
    const auto command = request.value("text").toString().toStdString();
    if (offset < 100 || offset > 3500 || call.empty() || call.size() > 15 || grid.size() > 6 ||
        command.empty() || command.size() > 210)
        throw std::invalid_argument("Invalid JS8 test message or audio offset.");
    const auto frames = gfsk8::pack(call, grid, command, mode);
    if (frames.empty() || frames.size() > 8)
        throw std::invalid_argument("Use a shorter test message. HF Lab supports up to eight frames per transmission.");
    const size_t slotSamples = gfsk8::submodeParms(mode).periodSeconds * sampleRate;
    std::vector<qint16> pcm;
    pcm.reserve(slotSamples * frames.size());
    for (const auto& frame : frames) {
        const auto audio = gfsk8::modulate(mode, frame.frameType, frame.payload, offset);
        if (audio.empty() || audio.size() > slotSamples) throw std::runtime_error("The modem could not encode a frame.");
        for (float sample : audio)
            pcm.push_back(static_cast<qint16>(12000 * std::clamp(sample, -1.0f, 1.0f)));
        pcm.resize(pcm.size() + slotSamples - audio.size());
    }
    WorkerIO::writeWav(request.value("path").toString(), pcm);
    return {{"frameCount", static_cast<int>(frames.size())}};
}

QJsonObject handle(const QJsonObject& request)
{
    if (request.value("protocol").toInt(-1) != 1) throw std::invalid_argument("Unsupported IPC version.");
    const auto operation = request.value("operation").toString();
    if (operation == "status")
        return {{"upstream", upstream}, {"sampleRate", sampleRate}, {"fileOnly", true}};
    if (operation == "decodeWav") return {{"frames", decode(request, readMode(request))}};
    if (operation == "encodeMessage") return encodeMessage(request, readMode(request));
    throw std::invalid_argument("Unknown gfsk8 operation.");
}
} // namespace

int main(int argc, char** argv) { return WorkerIO::runWorker(argc, argv, handle); }
