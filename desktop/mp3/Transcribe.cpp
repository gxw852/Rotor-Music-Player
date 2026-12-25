#define NOMINMAX
#ifndef ROTOR_MUSCRIPTOR
#define ORT_API_MANUAL_INIT
#endif
#include "AudioInput.hpp"
#ifdef ROTOR_MUSCRIPTOR
#include <muscriptor/muscriptor.hpp>
#else
#include <onnxruntime_cxx_api.h>
#endif
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <vector>

namespace fs = std::filesystem;

#ifdef ROTOR_MUSCRIPTOR
constexpr int Rate = 16000;
#else
// Basic Pitch 的输入尺寸和两个音高激活输出。每次取窗口中间部分，避免边缘重复或漏音。
constexpr int Rate = 22050, Window = 43844, Overlap = 30, Columns = 88;
constexpr int Hop = Window - Overlap * 256, Rows = 172, Kept = Rows - Overlap;
#endif

void report(int percent)
{
    static int previous = -1;
    if (percent != previous) {
        std::cout << percent << std::endl;
        previous = percent;
    }
}

std::vector<float> decode(const wchar_t* path)
{
    auto channels = decodeAudio(path, Rate, 1);
    auto audio = std::move(channels[0]);
    float peak = 0;
    for (float value : audio) peak = std::max(peak, std::abs(value));
    if (peak < 0.00012f) throw std::runtime_error("Audio is silent");
    // 低电平音频适度放大，模型激活值不直接作为电机力度。
    float gain = std::min(10.0f, 0.8f / peak);
    for (float& value : audio) value *= gain;
    return audio;
}
void writeInt(std::ofstream& file, int32_t value)
{
    file.write(reinterpret_cast<const char*>(&value), sizeof(value));
}

#ifdef ROTOR_MUSCRIPTOR
// MuScriptor 输出带乐器编号的多声部音符，供上位机按乐句和乐器提取真正的主奏声部。
void transcribe(const std::vector<float>& audio, const fs::path& folder, const fs::path& output)
{
    msl::LoadOptions load;
    load.on_progress = [](float p) { report(15 + int(p * 5)); };
    auto model = msl::Transcriber::load(folder / L"muscriptor-small-f16.gguf", load);
    if (!model)
        throw std::runtime_error(msl::describe(model.error()));
    msl::TranscribeOptions options;
    auto notes = model->transcribe(audio, options, [](const msl::TranscriptionUpdate& update) {
        report(20 + int(update.progress * 70));
        return true;
    });
    if (!notes)
        throw std::runtime_error(msl::describe(notes.error()));
    int duration = static_cast<int>(std::llround(double(audio.size()) * 1000 / Rate));
    std::ofstream file(output, std::ios::binary | std::ios::trunc);
    if (!file)
        throw std::runtime_error("Cannot create multi-instrument transcription result");
    file.write("RM01", 4);
    writeInt(file, duration);
    unsigned count = 0;
    for (const auto& note : *notes)
        if (!note.is_drum && note.pitch >= 0 && note.pitch <= 127 && note.offset > note.onset)
            count++;
    writeInt(file, count);
    for (const auto& note : *notes) {
        if (note.is_drum || note.pitch < 0 || note.pitch > 127 || note.offset <= note.onset)
            continue;
        int start = std::clamp(int(std::lround(note.onset * 1000)), 0, duration);
        int end = std::clamp(int(std::lround(note.offset * 1000)), start, duration);
        writeInt(file, start);
        writeInt(file, end);
        writeInt(file, note.pitch);
        writeInt(file, note.program);
    }
    if (!file)
        throw std::runtime_error("Cannot write transcription result");
}
#else
void transcribe(const std::vector<float>& audio, const fs::path& folder, const fs::path& output)
{
    HMODULE module = LoadLibraryExW((folder / L"onnxruntime.dll").c_str(), nullptr,
                                   LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    if (!module)
        throw std::runtime_error("Cannot load local ONNX Runtime DLL");
    auto getApi = reinterpret_cast<const OrtApiBase* (ORT_API_CALL*)()>(GetProcAddress(module, "OrtGetApiBase"));
    if (!getApi || !getApi()->GetApi(ORT_API_VERSION))
        throw std::runtime_error("Incompatible ONNX Runtime DLL");
    Ort::InitApi(getApi()->GetApi(ORT_API_VERSION));
    Ort::Env env(ORT_LOGGING_LEVEL_ERROR, "RotorMP3");
    env.DisableTelemetryEvents();
    Ort::SessionOptions options;
    options.SetIntraOpNumThreads(4);
    options.SetGraphOptimizationLevel(GraphOptimizationLevel::ORT_ENABLE_ALL);
    Ort::Session session(env, (folder / L"nmp.onnx").c_str(), options);
    auto memory = Ort::MemoryInfo::CreateCpu(OrtArenaAllocator, OrtMemTypeDefault);
    std::vector<float> window(Window, 0);
    constexpr int64_t shape[] = {1, Window, 1};
    const char* inputNames[] = {"serving_default_input_2:0"};
    const char* outputNames[] = {"StatefulPartitionedCall:1", "StatefulPartitionedCall:2"};
    auto input = Ort::Value::CreateTensor<float>(memory, window.data(), window.size(), shape, 3);
    int duration = static_cast<int>(std::llround(double(audio.size()) * 1000 / Rate));
    int frames = static_cast<int>((uint64_t(audio.size()) * Kept + Hop - 1) / Hop);
    std::ofstream file(output, std::ios::binary | std::ios::trunc);
    if (!file)
        throw std::runtime_error("Cannot create transcription result");
    file.write("RP01", 4);
    writeInt(file, duration);
    writeInt(file, frames);
    for (int base = 0; base < frames; base += Kept) {
        // 左右各保留 15 帧作为上下文，矩阵输出只使用中间 142 帧。
        int64_t offset = int64_t(base / Kept) * Hop - Overlap * 256 / 2;
        std::fill(window.begin(), window.end(), 0.0f);
        for (int i = 0; i < Window; ++i) {
            int64_t pos = offset + i;
            if (pos >= 0 && pos < static_cast<int64_t>(audio.size()))
                window[i] = audio[pos];
        }
        auto predictions = session.Run(Ort::RunOptions{nullptr}, inputNames, &input, 1, outputNames, 2);
        for (const auto& prediction : predictions) {
            auto dims = prediction.GetTensorTypeAndShapeInfo().GetShape();
            if (dims != std::vector<int64_t>{1, Rows, Columns})
                throw std::runtime_error("Unexpected Basic Pitch output shape");
        }
        const float* notes = predictions[0].GetTensorData<float>();
        const float* onsets = predictions[1].GetTensorData<float>();
        for (int t = 0; t < Kept && base + t < frames; ++t) {
            std::array<unsigned char, Columns * 2> row{};
            int64_t mid = int64_t(base + t) * Hop / Kept;
            double energy = 0;
            for (int64_t j = std::max<int64_t>(0, mid - 256); j < std::min<int64_t>(audio.size(), mid + 256); ++j)
                energy += audio[j] * audio[j];
            // 静音段直接置零，防止网络在无信号时产生虚假音符。
            if (energy > 512 * 0.0007 * 0.0007) {
                int index = (t + Overlap / 2) * Columns;
                for (int k = 0; k < Columns; ++k) {
                    row[k] = static_cast<unsigned char>(std::clamp(notes[index + k], 0.0f, 1.0f) * 255 + 0.5f);
                    row[Columns + k] = static_cast<unsigned char>(std::clamp(onsets[index + k], 0.0f, 1.0f) * 255 + 0.5f);
                }
            }
            file.write(reinterpret_cast<const char*>(row.data()), row.size());
        }
        report(15 + 75 * std::min(base + Kept, frames) / frames);
    }
    if (!file)
        throw std::runtime_error("Cannot write transcription result");
}
#endif

int wmain(int argc, wchar_t** argv)
{
    if (argc != 3)
        return 2;
    try {
        wchar_t executable[32768];
        if (!GetModuleFileNameW(nullptr, executable, 32768))
            throw std::runtime_error("Cannot locate transcription engine");
        report(2);
        auto audio = decode(argv[1]);
        report(15);
        transcribe(audio, fs::path(executable).parent_path(), fs::path(argv[2]));
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << std::endl;
        return 1;
    }
}

