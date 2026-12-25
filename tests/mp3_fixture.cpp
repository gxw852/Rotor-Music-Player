#define NOMINMAX
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <wrl/client.h>
#include <cmath>
#include <cstdint>
#include <iostream>
#include <stdexcept>
#include <algorithm>

using Microsoft::WRL::ComPtr;
constexpr int Rate = 44100;
constexpr double Pi = 3.14159265358979323846;

void check(HRESULT hr)
{
    if (FAILED(hr)) {
        std::cerr << "Media Foundation HRESULT: " << std::hex << static_cast<unsigned>(hr) << '\n';
        throw std::runtime_error("MP3 fixture encoding failed");
    }
}

double tone(int key, double time, double length, int instrument)
{
    double f = 440 * std::pow(2.0, (key - 69) / 12.0);
    double phase = 2 * Pi * f * time;
    double gate = std::max(0.0, std::min({1.0, time / 0.018, (length - time) / 0.045}));
    if (instrument == 0)
        return gate * (std::sin(phase) + 0.32 * std::sin(2 * phase) + 0.12 * std::sin(3 * phase));
    if (instrument == 1)
        return gate * std::exp(-2.0 * time) * (std::sin(phase) + 0.45 * std::sin(2 * phase));
    return gate * (std::sin(phase) + 0.18 * std::sin(3 * phase));
}

// 生成已知旋律的双声道 MP3。两首曲目使用不同音区、节奏和伴奏音色，便于核验转谱结果。
void create(const wchar_t* path, int variant, int beats = 16, double interval = 0, bool silent = false)
{
    constexpr int melodies[3][16] = {
        {72, 74, 76, 79, 77, 76, 74, 72, 76, 79, 81, 79, 77, 74, 72, 72},
        {67, 69, 72, 71, 69, 67, 64, 67, 72, 74, 76, 74, 71, 69, 67, 67},
        {67, 67, 69, 67, 72, 71, 67, 67, 79, 76, 72, 71, 69, 77, 76, 74}
    };
    const double step = interval > 0 ? interval : variant ? 0.42 : 0.5;
    int samples = static_cast<int>(beats * step * Rate);
    ComPtr<IMFSinkWriter> writer;
    check(MFCreateSinkWriterFromURL(path, nullptr, nullptr, writer.GetAddressOf()));
    ComPtr<IMFMediaType> output, input;
    check(MFCreateMediaType(output.GetAddressOf()));
    check(output->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio));
    check(output->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_MP3));
    check(output->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, Rate));
    check(output->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2));
    check(output->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 16000));
    DWORD stream = 0;
    check(writer->AddStream(output.Get(), &stream));
    check(MFCreateMediaType(input.GetAddressOf()));
    check(input->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio));
    check(input->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM));
    check(input->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2));
    check(input->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, Rate));
    check(input->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16));
    check(input->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, 4));
    check(input->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, Rate * 4));
    check(writer->SetInputMediaType(stream, input.Get(), nullptr));
    check(writer->BeginWriting());
    for (int offset = 0; offset < samples; offset += 2048) {
        int count = std::min(samples - offset, 2048);
        ComPtr<IMFMediaBuffer> buffer;
        check(MFCreateMemoryBuffer(count * 4, buffer.GetAddressOf()));
        BYTE* bytes = nullptr;
        check(buffer->Lock(&bytes, nullptr, nullptr));
        auto pcm = reinterpret_cast<int16_t*>(bytes);
        for (int i = 0; i < count; ++i) {
            double t = double(offset + i) / Rate;
            int beat = std::min(beats - 1, static_cast<int>(t / step));
            double local = t - beat * step;
            int chord = (beat / 4) % 4;
            int root[] = {48, 53, 55, 48};
            double bass = 0.10 * tone(root[chord] - 12, local, step, 2);
            double pad = 0.075 * (tone(root[chord], local, step, 1) + tone(root[chord] + 7, local, step, 1));
            double lead = 0.46 * tone(melodies[variant][beat % 16], local, step, variant == 1 ? 1 : 0);
            pcm[i * 2] = static_cast<int16_t>((lead + bass + pad) * 30000);
            pcm[i * 2 + 1] = static_cast<int16_t>((lead + bass * 0.8 + pad * 1.1) * 30000);
            if (silent)
                pcm[i * 2] = pcm[i * 2 + 1] = 0;
        }
        check(buffer->Unlock());
        check(buffer->SetCurrentLength(count * 4));
        ComPtr<IMFSample> sample;
        check(MFCreateSample(sample.GetAddressOf()));
        check(sample->AddBuffer(buffer.Get()));
        check(sample->SetSampleTime(int64_t(offset) * 10000000 / Rate));
        check(sample->SetSampleDuration(int64_t(count) * 10000000 / Rate));
        check(writer->WriteSample(stream, sample.Get()));
    }
    check(writer->Finalize());
}

int wmain()
{
    try {
        check(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
        check(MFStartup(MF_VERSION));
        create(L"build/合奏测试 1.mp3", 0);
        create(L"build/合奏测试 2.mp3", 1);
        create(L"build/八度旋律测试.mp3", 2);
        create(L"build/长曲测试.mp3", 0, 1600, 0.23);
        create(L"build/静音测试.mp3", 0, 2, 0, true);
        MFShutdown();
        CoUninitialize();
        std::cout << "PASS generated multi-instrument, long and silent MP3 fixtures\n";
        return 0;
    } catch (const std::exception& e) {
        std::cerr << e.what() << '\n';
        return 1;
    }
}
