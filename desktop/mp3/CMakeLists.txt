cmake_minimum_required(VERSION 3.24)
project(RotorMultiTranscribe LANGUAGES C CXX)

# 使用固定版本的本地源码，部署后的转谱程序无需联网。
set(MUSCRIPTOR_BUILD_TESTS OFF CACHE BOOL "" FORCE)
set(MUSCRIPTOR_BUILD_BENCH OFF CACHE BOOL "" FORCE)
set(MUSCRIPTOR_VULKAN OFF CACHE BOOL "" FORCE)
set(MUSCRIPTOR_METAL OFF CACHE BOOL "" FORCE)
add_subdirectory("${MUSCRIPTOR_SOURCE}/cpp" muscriptor)

add_executable(TranscribeMulti Transcribe.cpp)
target_compile_features(TranscribeMulti PRIVATE cxx_std_23)
target_compile_definitions(TranscribeMulti PRIVATE ROTOR_MUSCRIPTOR)
target_link_libraries(TranscribeMulti PRIVATE muscriptor_ggml mfreadwrite mfplat mfuuid ole32 uuid)
if(MINGW)
    target_link_options(TranscribeMulti PRIVATE -municode -static)
endif()
