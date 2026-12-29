cmake_minimum_required(VERSION 3.18)
project(photon_depth LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

set(MNN_INCLUDE_DIR "" CACHE PATH "Path to MNN include directory (containing MNN/Interpreter.hpp)")
set(MNN_LIB_DIR "" CACHE PATH "Path to prebuilt MNN Android arm64-v8a directory (containing libMNN.so)")

if(NOT MNN_INCLUDE_DIR)
    set(MNN_INCLUDE_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../../artifacts/poc-2d3d/mnn/win/mnn_3.6.2_windows_x64_cpu_opencl_vulkan_avx512/include")
endif()

if(NOT MNN_LIB_DIR)
    set(MNN_LIB_DIR "${CMAKE_CURRENT_SOURCE_DIR}/../../artifacts/poc-2d3d/mnn/android/mnn_3.6.2_android_armv7_armv8_cpu_opencl_vulkan/arm64-v8a")
endif()

if(NOT EXISTS "${MNN_INCLUDE_DIR}/MNN/Interpreter.hpp")
    message(FATAL_ERROR "MNN headers not found under MNN_INCLUDE_DIR=${MNN_INCLUDE_DIR}")
endif()

if(ANDROID)
    set(MNN_SO_PATH "${MNN_LIB_DIR}/libMNN.so")
    if(NOT EXISTS "${MNN_SO_PATH}")
        message(FATAL_ERROR "Prebuilt libMNN.so not found at ${MNN_SO_PATH}")
    endif()

    add_library(MNN::MNN SHARED IMPORTED)
    set_target_properties(MNN::MNN PROPERTIES
        IMPORTED_LOCATION "${MNN_SO_PATH}"
        INTERFACE_INCLUDE_DIRECTORIES "${MNN_INCLUDE_DIR}"
    )

    add_library(photon_depth SHARED
        photon_depth_mnn.cpp
        photon_matting_mnn.cpp
        photon_matting.h
        photon_matting_impl.hpp
        photon_depth.h
        depth_stabilizer.hpp
    )

    target_include_directories(photon_depth PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}")
    target_compile_definitions(photon_depth PRIVATE PHOTON_DEPTH_EXPORTS)
    target_compile_options(photon_depth PRIVATE
        -O3
        -Wall
        -Wextra
        -fvisibility=hidden
        -fvisibility-inlines-hidden
    )

    find_library(ANDROID_LOG_LIB log)
    target_link_libraries(photon_depth PRIVATE MNN::MNN ${ANDROID_LOG_LIB})
    set_target_properties(photon_depth PROPERTIES
        OUTPUT_NAME "photon_depth"
    )
else()
    add_executable(test_depth_stabilizer
        test_depth_stabilizer.cpp
        depth_stabilizer.hpp
    )
    target_include_directories(test_depth_stabilizer PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}")
    target_compile_options(test_depth_stabilizer PRIVATE -O2 -Wall -Wextra)
endif()
