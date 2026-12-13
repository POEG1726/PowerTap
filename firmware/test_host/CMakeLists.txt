# Host-side unit tests for the pure-C firmware modules (no ESP-IDF headers).
# Built with MSVC; uses the Unity copy shipped inside ESP-IDF.
cmake_minimum_required(VERSION 3.16)
project(pt_tests C)

file(TO_CMAKE_PATH "$ENV{IDF_PATH}" IDF_DIR)
set(UNITY_DIR ${IDF_DIR}/components/unity/unity/src)
set(MAIN_DIR ${CMAKE_CURRENT_SOURCE_DIR}/../main)

file(GLOB TEST_SRCS ${CMAKE_CURRENT_SOURCE_DIR}/test_*.c)
set(MODULES
    ${MAIN_DIR}/bl0942_proto.c
    ${MAIN_DIR}/energy.c
    ${MAIN_DIR}/relay_logic.c
    ${MAIN_DIR}/meter_logic.c
    ${MAIN_DIR}/sample_codec.c
)
foreach(m ${MODULES})
    if(EXISTS ${m})
        list(APPEND PRESENT ${m})
    endif()
endforeach()

add_executable(pt_tests ${TEST_SRCS} ${PRESENT} ${UNITY_DIR}/unity.c)
target_include_directories(pt_tests PRIVATE ${UNITY_DIR} ${MAIN_DIR})
target_compile_definitions(pt_tests PRIVATE UNITY_INCLUDE_DOUBLE PT_HOST_TEST _CRT_SECURE_NO_WARNINGS)
if(MSVC)
    target_compile_options(pt_tests PRIVATE /W4 /WX /wd4100 /wd4310)
endif()
