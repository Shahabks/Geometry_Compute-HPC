#include <iostream>
#include <malloc.h>
#include <vector>
#include <thread>
#include <atomic>
#include <mutex>
#include <map>
#include <string>
#include <future>

// L1 Cache line alignment to prevent false sharing
struct alignas(64) HpcState {
    std::atomic<bool> busy{false};
    std::atomic<double> progress{0.0};
    std::mutex msgMutex;
    std::string status_message = "Idle";
};

static HpcState globalState;

extern "C" {
    __declspec(dllexport) void RunCompute(int iterations) {
        if (globalState.busy.exchange(true)) return;

        globalState.progress = 0.0;
        {
            std::lock_guard<std::mutex> lock(globalState.msgMutex);
            globalState.status_message = "Running C++ Native...";
        }

        std::thread([iterations]() {
            // Dynamic Memory Management: Allocate aligned memory for cache efficiency
            double* data = (double*)_aligned_malloc(1024 * sizeof(double), 64);

            // Example of a multithreaded loop (Simplified)
            for(int i = 0; i < iterations; ++i) {
                data[i % 1024] = i * 1.5;
                
                // Update progress occasionally to reduce atomic overhead
                if (i % 100 == 0) {
                    globalState.progress = (double)i / iterations * 100;
                }
            }

            globalState.busy = false;
            globalState.progress = 100.0;
            _aligned_free(data);
        }).detach();
    }

    __declspec(dllexport) double GetProgress() {
        return globalState.progress.load();
    }
    
    __declspec(dllexport) bool IsBusy() {
        return globalState.busy.load();
    }
}