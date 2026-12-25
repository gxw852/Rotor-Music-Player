#define ORT_API_MANUAL_INIT
#include "AudioInput.hpp"
#include <onnxruntime_cxx_api.h>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <iostream>
#include <memory>
#include <thread>

namespace fs = std::filesystem;
constexpr unsigned Rate = 44100;
constexpr size_t Segment = 343980, Overlap = Segment / 4, Stride = Segment - Overlap;
constexpr size_t Voices = 5;
constexpr const wchar_t* Names[Voices] = {L"melodic", L"other", L"vocals", L"guitar", L"piano"};

// 按声部连续写入单声道 WAV。每次只保存一个模型窗口的中间结果，长曲不会累积六份浮点音频。
class WaveWriter {
    std::ofstream file;
    size_t count = 0;
    double energy = 0;
    float peak = 0;
    void u16(uint16_t value) { file.write(reinterpret_cast<const char*>(&value), 2); }
    void u32(uint32_t value) { file.write(reinterpret_cast<const char*>(&value), 4); }
public:
    WaveWriter(const fs::path& path, size_t samples) : file(path, std::ios::binary | std::ios::trunc)
    {
        if (!file || samples > (UINT32_MAX - 36) / 2)
            throw std::runtime_error("Cannot create separated audio");
        file.write("RIFF", 4); u32(static_cast<uint32_t>(36 + samples * 2));
        file.write("WAVEfmt ", 8); u32(16); u16(1); u16(1);
        u32(Rate); u32(Rate * 2); u16(2); u16(16);
        file.write("data", 4); u32(static_cast<uint32_t>(samples * 2));
    }
    void append(const std::vector<float>& mix, const std::vector<float>& weights, size_t samples)
    {
        std::vector<int16_t> pcm(samples);
        for (size_t i = 0; i < samples; ++i) {
            float value = mix[i] / std::max(weights[i], 1e-8f);
            if (!std::isfinite(value)) throw std::runtime_error("Invalid separated audio samples");
            energy += double(value) * value;
            peak = std::max(peak, std::abs(value));
            pcm[i] = static_cast<int16_t>(std::lround(std::clamp(value, -1.0f, 1.0f) * 32767));
        }
        file.write(reinterpret_cast<const char*>(pcm.data()), pcm.size() * 2);
        if (!file) throw std::runtime_error("Cannot write separated audio");
        count += samples;
    }
    double rms() const { return count ? std::sqrt(energy / count) : 0; }
    float max() const { return peak; }
    void finish() { file.close(); if (!file) throw std::runtime_error("Cannot close separated audio"); }
};

void separate(const std::vector<std::vector<float>>& input, const fs::path& folder, const fs::path& output)
{
    const size_t total = input[0].size();
    HMODULE module = LoadLibraryExW((folder / L"onnxruntime.dll").c_str(), nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    if (!module) throw std::runtime_error("Cannot load local ONNX Runtime DLL");
    auto getApi = reinterpret_cast<const OrtApiBase* (ORT_API_CALL*)()>(GetProcAddress(module, "OrtGetApiBase"));
    if (!getApi || !getApi()->GetApi(ORT_API_VERSION)) throw std::runtime_error("Incompatible ONNX Runtime DLL");
    Ort::InitApi(getApi()->GetApi(ORT_API_VERSION));
    Ort::Env env(ORT_LOGGING_LEVEL_ERROR, "RotorSeparation");
    env.DisableTelemetryEvents();
    Ort::SessionOptions options;
    options.SetIntraOpNumThreads(std::clamp(std::thread::hardware_concurrency() / 2, 2u, 8u));
    options.SetGraphOptimizationLevel(GraphOptimizationLevel::ORT_ENABLE_ALL);
    Ort::Session session(env, (folder / L"htdemucs_6s_fp16weights.onnx").c_str(), options);
    std::cout << 12 << std::endl;
    if (!fs::is_directory(output)) throw std::runtime_error("Output directory missing");
    std::array<std::unique_ptr<WaveWriter>, Voices> files;
    std::array<std::vector<float>, Voices> mix;
    for (size_t i = 0; i < Voices; ++i) {
        files[i] = std::make_unique<WaveWriter>(output / (std::wstring(Names[i]) + L".wav"), total);
        mix[i].resize(Segment);
    }
    std::vector<float> weights(Segment), chunk(2 * Segment), removed(Segment);
    double removedEnergy = 0, inputEnergy = 0;
    for (size_t i = 0; i < total; ++i) {
        double mono = (input[0][i] + input[1][i]) * 0.5;
        inputEnergy += mono * mono;
    }
    constexpr int64_t shape[] = {1, 2, Segment};
    const char* inputNames[] = {"mix"};
    const char* outputNames[] = {"stems"};
    auto memory = Ort::MemoryInfo::CreateCpu(OrtArenaAllocator, OrtMemTypeDefault);
    auto tensor = Ort::Value::CreateTensor<float>(memory, chunk.data(), chunk.size(), shape, 3);
    for (size_t start = 0; start < total; start += Stride) {
        const size_t length = std::min(Segment, total - start);
        const bool final = start + length == total;
        std::fill(chunk.begin(), chunk.end(), 0);
        for (size_t c = 0; c < 2; ++c)
            std::copy_n(input[c].data() + start, length, chunk.data() + c * Segment);
        auto result = session.Run(Ort::RunOptions{nullptr}, inputNames, &tensor, 1, outputNames, 1);
        if (result[0].GetTensorTypeAndShapeInfo().GetShape() != std::vector<int64_t>{1, 6, 2, Segment})
            throw std::runtime_error("Unexpected Demucs output shape");
        const float* stems = result[0].GetTensorData<float>();
        // 0 鼓、1 贝斯、2 其他、3 人声、4 吉他、5 钢琴。仅保留与旋律相关的四个声部。
        // 25% 重叠区线性交叉淡化；歌曲首尾不施加无意义的淡入淡出。
        for (size_t i = 0; i < length; ++i) {
            float w = 1.0f;
            if (start && i < Overlap) w = float(i) / float(Overlap - 1);
            if (!final && i >= Stride) w = float(Segment - 1 - i) / float(Overlap - 1);
            weights[i] += w;
            float accompaniment = (stems[i] + stems[Segment + i] +
                stems[2 * Segment + i] + stems[3 * Segment + i]) * 0.5f;
            removed[i] += accompaniment * w;
            float melodic = 0;
            for (size_t voice = 1; voice < Voices; ++voice) {
                size_t stem = voice + 1;
                float value = (stems[(stem * 2) * Segment + i] + stems[(stem * 2 + 1) * Segment + i]) * 0.5f;
                mix[voice][i] += value * w;
                melodic += value;
            }
            mix[0][i] += melodic * w;
        }
        size_t flush = final ? length : Stride;
        for (size_t i = 0; i < flush; ++i) {
            float sample = removed[i] / std::max(weights[i], 1e-8f);
            removedEnergy += double(sample) * sample;
        }
        for (size_t i = 0; i < Voices; ++i) {
            files[i]->append(mix[i], weights, flush);
            if (!final) {
                std::move(mix[i].begin() + Stride, mix[i].end(), mix[i].begin());
                std::fill(mix[i].begin() + Overlap, mix[i].end(), 0);
            }
        }
        std::cout << 12 + 78 * (start + flush) / total << std::endl;
        if (final) break;
        std::move(weights.begin() + Stride, weights.end(), weights.begin());
        std::fill(weights.begin() + Overlap, weights.end(), 0);
        std::move(removed.begin() + Stride, removed.end(), removed.begin());
        std::fill(removed.begin() + Overlap, removed.end(), 0);
    }
    std::ofstream stats(output / L"stems.txt", std::ios::trunc);
    stats << std::setprecision(9);
    for (size_t i = 0; i < Voices; ++i) {
        files[i]->finish();
        stats << fs::path(Names[i]).string() << ' ' << files[i]->rms() << ' ' << files[i]->max() << '\n';
    }
    // 低干扰的单乐器录音可优先保留原始音频的音符细节。
    stats << "original " << std::sqrt(inputEnergy / total) << " 0\n";
    stats << "removed " << std::sqrt(removedEnergy / total) << " 0\n";
    if (!stats) throw std::runtime_error("Cannot write stem metadata");
}

int wmain(int argc, wchar_t** argv)
{
    if (argc != 3) return 2;
    try {
        wchar_t executable[32768];
        if (!GetModuleFileNameW(nullptr, executable, 32768)) throw std::runtime_error("Cannot locate separation engine");
        std::cout << 2 << std::endl;
        auto audio = decodeAudio(argv[1], Rate, 2);
        double energy = 0;
        for (const auto& channel : audio)
            for (float value : channel) energy += double(value) * value;
        if (energy / (2 * audio[0].size()) < 1e-10) throw std::runtime_error("Audio is silent");
        std::cout << 8 << std::endl;
        separate(audio, fs::path(executable).parent_path(), fs::path(argv[2]));
        return 0;
    } catch (const std::exception& error) {
        std::cerr << error.what() << std::endl;
        return 1;
    }
}
