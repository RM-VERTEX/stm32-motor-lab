cmake_minimum_required(VERSION 3.22)

#
# This file is generated only once,
# and is not re-generated if converter is called multiple times.
#
# User is free to modify the file as much as necessary
#

# Setup compiler settings
set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_C_EXTENSIONS ON)


# Define the build type
if(NOT CMAKE_BUILD_TYPE)
    set(CMAKE_BUILD_TYPE "Debug")
endif()

# Set the project name
set(CMAKE_PROJECT_NAME PID-research)

# Enable compile command to ease indexing with e.g. clangd
set(CMAKE_EXPORT_COMPILE_COMMANDS TRUE)

# Core project settings
project(${CMAKE_PROJECT_NAME})
message("Build type: " ${CMAKE_BUILD_TYPE})

# Enable CMake support for ASM and C languages
enable_language(C ASM)

# Create an executable object type
add_executable(${CMAKE_PROJECT_NAME})
option(ENCODER_PUSH_TEST "Passive 115200 encoder test with motor disabled" OFF)
option(ENCODER_PUSH_RUN "115200 push reception with open-loop drive" OFF)
if(ENCODER_PUSH_RUN)
    if(ENCODER_PUSH_TEST OR ENCODER_SETUP OR ENCODER_RESTORE)
        message(FATAL_ERROR "Drive and commissioning profiles cannot be combined")
    endif()
    target_compile_definitions(${CMAKE_PROJECT_NAME} PRIVATE ENCODER_PUSH_RUN)
endif()
option(ENCODER_SETUP "Configure JY-ME01 for 100 Hz, motor disabled" OFF)
option(ENCODER_RESTORE "Restore JY-ME01 to 9600 polling, motor disabled" OFF)
if(ENCODER_SETUP AND ENCODER_RESTORE)
    message(FATAL_ERROR "Choose only one encoder configuration")
endif()
if(ENCODER_SETUP OR ENCODER_RESTORE)
    set(ENCODER_PUSH_TEST ON)
    if(ENCODER_RESTORE)
        target_compile_definitions(${CMAKE_PROJECT_NAME} PRIVATE ENCODER_RESTORE)
    else()
        target_compile_definitions(${CMAKE_PROJECT_NAME} PRIVATE ENCODER_SETUP)
    endif()
endif()
if(ENCODER_PUSH_TEST)
    target_compile_definitions(${CMAKE_PROJECT_NAME} PRIVATE ENCODER_PUSH_TEST)
endif()

# Add STM32CubeMX generated sources
add_subdirectory(cmake/stm32cubemx)

# Link directories setup
target_link_directories(${CMAKE_PROJECT_NAME} PRIVATE
    # Add user defined library search paths
)

# Add sources to executable
target_sources(${CMAKE_PROJECT_NAME} PRIVATE
    Core/Src/motor.c
    Core/Src/encoder.c
    Core/Src/oled.c
)

# Add include paths
target_include_directories(${CMAKE_PROJECT_NAME} PRIVATE
    # Add user defined include paths
)

# Add project symbols (macros)
target_compile_definitions(${CMAKE_PROJECT_NAME} PRIVATE
    # Add user defined symbols
)

# Remove wrong libob.a library dependency when using cpp files
list(REMOVE_ITEM CMAKE_C_IMPLICIT_LINK_LIBRARIES ob)

# Add linked libraries
target_link_libraries(${CMAKE_PROJECT_NAME}
    stm32cubemx

    # Add user defined libraries
)


# Export the CMake image alongside its ELF. Keil has a separate output folder.
add_custom_command(TARGET ${CMAKE_PROJECT_NAME} POST_BUILD
    COMMAND ${CMAKE_OBJCOPY} -O ihex "$<TARGET_FILE:${CMAKE_PROJECT_NAME}>"
            "${CMAKE_CURRENT_BINARY_DIR}/${CMAKE_PROJECT_NAME}.hex"
    VERBATIM
)

# This project does not use LTO. Avoid loading the GCC plugin from a Unicode path.
if(CMAKE_HOST_WIN32 AND CMAKE_C_COMPILER_ID STREQUAL "GNU")
    target_link_options(${CMAKE_PROJECT_NAME} PRIVATE -fno-use-linker-plugin)
endif()
