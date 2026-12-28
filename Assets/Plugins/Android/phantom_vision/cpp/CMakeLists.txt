cmake_minimum_required(VERSION 3.10.2)
project(phantom_vision LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

add_library(phantom_vision SHARED
    phantom_vision.cpp
)

target_include_directories(phantom_vision PUBLIC ${CMAKE_CURRENT_SOURCE_DIR})

target_compile_options(phantom_vision PRIVATE
    -O3
    -ffast-math
    -fvisibility=hidden
    -Wall
    -Wextra
)

find_library(log-lib log)
find_library(android-lib android)
target_link_libraries(phantom_vision
    ${log-lib}
    ${android-lib}
)
