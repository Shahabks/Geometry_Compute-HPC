# Geometry-Compute-HPC

A high-performance geometry compute engine for Rhino/Grasshopper, utilizing a hybrid C# and Native C++ architecture optimized for modern hardware.

## Features
- **Multithreading**: Full parallel execution using `Parallel.For` in C# and `std::thread` in C++ for maximum CPU utilization.
- **Dynamic Memory Management**: Implementation of `ArrayPool<T>` in managed code and manual `_aligned_malloc` in native code to minimize GC overhead and fragmentation.
- **L1/L2/L3 Cache Management**: Optimized memory access patterns using `Span<T>` and cache-line alignment (`alignas(64)`) to prevent false sharing and maximize cache hits.
- **Asynchronous Processing**: Fully non-blocking `async/await` pattern ensures the Rhino/Grasshopper UI remains responsive during heavy computations.

## How to Build
1. Ensure you have .NET 8 SDK and Visual Studio C++ Build Tools installed.
2. Run the requirements check:
   ```powershell
   .\check_requirements.ps1
   ```
3. Build the DLLs:
   ```powershell
   .\build.ps1
   ```

## Usage
Reference the `Geometry-Compute-HPC.dll` in your Grasshopper C# component. Ensure `GeometryComputeNative.dll` is in the same directory at runtime.