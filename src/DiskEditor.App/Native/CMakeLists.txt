cmake_minimum_required(VERSION 3.20)
project(diskengine C)

if (WIN32)
    add_library(diskengine SHARED parser.c windows.c)
    target_link_libraries(diskengine PRIVATE setupapi)
    set_target_properties(diskengine PROPERTIES C_STANDARD 99)

    if (MSVC)
        set_property(TARGET diskengine PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
        target_compile_options(diskengine PRIVATE /utf-8)
    endif()
endif()
