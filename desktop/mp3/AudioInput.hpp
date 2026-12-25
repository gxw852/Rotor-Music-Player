#pragma once
#define NOMINMAX
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <wrl/client.h>
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <stdexcept>
#include <vector>

inline void check(HRESULT result, const char* message)
{
    if (FAILED(result)) throw std::runtime_error(message);
}

struct MediaSession
{
    MediaSession()
    {
        check(CoInitializeEx(nullptr, COINIT_MULTITHREADED), "COM initialization failed");
        if (FAILED(MFStartup(MF_VERSION))) {
            CoUninitialize();
            throw std::runtime_error("Windows Media Foundation initialization failed");
        }
    }
    ~MediaSession() { MFShutdown(); CoUninitialize(); }
};

// 低通插值重采样，保持原始音频的时间线。分轨模型要求 44.1 kHz，转谱模型使用各自的采样率。
inline std::vector<float> resample(const std::vector<float>& source, unsigned sourceRate, unsigned targetRate)
{
    if (sourceRate == targetRate) return source;
    constexpr int Radius = 12, Phases = 128;
    constexpr double Pi = 3.14159265358979323846;
    std::array<std::array<float, Radius * 2>, Phases> filter{};
    double cutoff = 0.92 * std::min(1.0, double(targetRate) / sourceRate);
    for (int phase = 0; phase < Phases; ++phase) {
        double sum = 0;
        for (int tap = 0; tap < Radius * 2; ++tap) {
            double x = tap - Radius + 1 - double(phase) / Phases;
            double sinc = std::abs(x) < 1e-9 ? cutoff : std::sin(Pi * cutoff * x) / (Pi * x);
            double weight = sinc * (0.5 + 0.5 * std::cos(Pi * x / Radius));
            filter[phase][tap] = static_cast<float>(weight);
            sum += weight;
        }
        for (auto& weight : filter[phase]) weight = static_cast<float>(weight / sum);
    }
    size_t count = static_cast<size_t>(std::llround(double(source.size()) * targetRate / sourceRate));
    std::vector<float> samples(count);
    for (size_t i = 0; i < count; ++i) {
        uint64_t pos = uint64_t(i) * sourceRate;
        int64_t center = pos / targetRate;
        int phase = (pos % targetRate) * Phases / targetRate;
        for (int tap = 0; tap < Radius * 2; ++tap) {
            int64_t j = center + tap - Radius + 1;
            if (j >= 0 && j < static_cast<int64_t>(source.size()))
                samples[i] += source[j] * filter[phase][tap];
        }
    }
    return samples;
}

// 返回按声道分别存放的 [-1,1] PCM。单声道转谱保持原平均混音方式；分轨保留立体声空间信息。
inline std::vector<std::vector<float>> decodeAudio(const wchar_t* path, unsigned targetRate, unsigned outputChannels)
{
    using Microsoft::WRL::ComPtr;
    constexpr unsigned MaxSeconds = 30 * 60;
    MediaSession media;
    ComPtr<IMFSourceReader> reader;
    check(MFCreateSourceReaderFromURL(path, nullptr, reader.GetAddressOf()), "Cannot open audio file");
    check(reader->SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, FALSE), "Cannot select audio stream");
    check(reader->SetStreamSelection(MF_SOURCE_READER_FIRST_AUDIO_STREAM, TRUE), "Audio stream missing");
    ComPtr<IMFMediaType> requested, actual;
    check(MFCreateMediaType(requested.GetAddressOf()), "Cannot create audio format");
    check(requested->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio), "Audio format failed");
    check(requested->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM), "PCM format failed");
    check(requested->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16), "PCM bit depth failed");
    check(reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, nullptr, requested.Get()), "Cannot decode to PCM");
    check(reader->GetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, actual.GetAddressOf()), "Cannot read PCM format");
    UINT32 rate, channels, bits;
    check(actual->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, &rate), "Missing sample rate");
    check(actual->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, &channels), "Missing channels");
    check(actual->GetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, &bits), "Missing PCM depth");
    if (rate < 8000 || rate > 192000 || channels < 1 || channels > 8 || bits != 16 || outputChannels < 1 || outputChannels > 2)
        throw std::runtime_error("Unsupported decoded audio format");
    std::vector<std::vector<float>> audio(outputChannels);
    for (;;) {
        ComPtr<IMFSample> sample;
        DWORD flags = 0;
        check(reader->ReadSample(MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, nullptr, &flags, nullptr, sample.GetAddressOf()), "Audio decoding failed");
        if (flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED))
            throw std::runtime_error("Audio stream format changed or decoding failed");
        if (sample) {
            ComPtr<IMFMediaBuffer> buffer;
            check(sample->ConvertToContiguousBuffer(buffer.GetAddressOf()), "Cannot read PCM samples");
            BYTE* bytes = nullptr;
            DWORD length = 0;
            check(buffer->Lock(&bytes, nullptr, &length), "Cannot lock PCM samples");
            size_t frames = length / (channels * sizeof(int16_t));
            if (audio[0].size() + frames > size_t(rate) * MaxSeconds) {
                buffer->Unlock();
                throw std::runtime_error("Audio exceeds 30 minutes");
            }
            const auto pcm = reinterpret_cast<const int16_t*>(bytes);
            for (size_t i = 0; i < frames; ++i) {
                if (channels == 2 && outputChannels == 2) {
                    for (unsigned c = 0; c < 2; ++c) audio[c].push_back(pcm[i * 2 + c] / 32768.0f);
                } else {
                    float mixed = 0;
                    for (unsigned c = 0; c < channels; ++c) mixed += pcm[i * channels + c];
                    for (auto& channel : audio) channel.push_back(mixed / (32768.0f * channels));
                }
            }
            buffer->Unlock();
        }
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) break;
    }
    if (audio[0].empty()) throw std::runtime_error("Audio contains no samples");
    if (rate != targetRate)
        for (auto& channel : audio) channel = resample(channel, rate, targetRate);
    return audio;
}
