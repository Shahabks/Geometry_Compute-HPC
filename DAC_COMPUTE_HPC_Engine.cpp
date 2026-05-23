#include <pybind11/pybind11.h>
#include <pybind11/eval.h>
#include <thread>
#include <mutex>
#include <string>
#include <memory>
#include <vector>
#include <algorithm>
#include <stdexcept>

namespace py = pybind11;

class StateManager {
private:
    std::mutex mtx;
    bool busy;
    double progress;
    double total;
    std::string status_message;
    py::object result;
    py::object error;

    void reset_internal() {
        busy = false;
        progress = 0.0;
        total = 0.0;
        status_message = "Idle";
        result = py::none();
        error = py::none();
    }

public:
    StateManager() { 
        reset_internal(); 
    }

    py::dict get_state() {
        std::lock_guard<std::mutex> lock(mtx);
        py::dict d;
        d["busy"] = busy;
        d["progress"] = progress;
        d["total"] = total;
        d["status_message"] = status_message;
        d["result"] = result;
        d["error"] = error;
        return d;
    }

    void update(py::dict updates) {
        std::lock_guard<std::mutex> lock(mtx);
        if (updates.contains("busy")) busy = updates["busy"].cast<bool>();
        if (updates.contains("progress")) progress = updates["progress"].cast<double>();
        if (updates.contains("total")) total = updates["total"].cast<double>();
        if (updates.contains("status_message")) status_message = updates["status_message"].cast<std::string>();
        if (updates.contains("result")) result = updates["result"];
        if (updates.contains("error")) error = updates["error"];
    }

    bool is_busy() {
        std::lock_guard<std::mutex> lock(mtx);
        return busy;
    }

    void reset() {
        std::lock_guard<std::mutex> lock(mtx);
        reset_internal();
    }
};

// Struct to safely pass Python objects into the C++ thread
struct ThreadArgs {
    py::function target_func;
    py::args args;
    py::kwargs kwargs;
};

class AsyncRunner {
private:
    std::shared_ptr<StateManager> state_manager;
    std::thread worker_thread;

public:
    AsyncRunner() : state_manager(std::make_shared<StateManager>()) {}

    ~AsyncRunner() {
        if (worker_thread.joinable()) {
            worker_thread.join();
        }
    }

    std::shared_ptr<StateManager> get_state_manager() {
        return state_manager;
    }

    bool run(py::function target_func, py::args args, py::kwargs kwargs) {
        if (state_manager->is_busy()) {
            return false; // Prevent concurrent executions
        }

        state_manager->reset();
        
        py::dict init_update;
        init_update["busy"] = true;
        init_update["status_message"] = "Starting...";
        state_manager->update(init_update);

        if (worker_thread.joinable()) {
            worker_thread.join(); // Clean up the previous thread before starting a new one
        }

        // Heap-allocate the arguments so they safely cross the thread boundary
        auto t_args = new ThreadArgs{target_func, args, kwargs};

        worker_thread = std::thread([this, t_args]() {
            // CRITICAL: Acquire the Python GIL before touching ANY Python objects in the new thread
            py::gil_scoped_acquire gil;

            try {
                // Inject the state manager
                t_args->kwargs["state"] = this->state_manager;
                
                // Execute the agnostic function
                py::object result = t_args->target_func(*(t_args->args), **(t_args->kwargs));

                py::dict complete_update;
                complete_update["busy"] = false;
                complete_update["progress"] = 100.0;
                complete_update["status_message"] = "Complete";
                complete_update["result"] = result;
                this->state_manager->update(complete_update);

            } catch (py::error_already_set& e) {
                // Catch Python errors
                py::dict err_update;
                err_update["busy"] = false;
                err_update["status_message"] = "Error Occurred";
                err_update["error"] = py::str(e.what());
                this->state_manager->update(err_update);
            } catch (std::exception& e) {
                // Catch C++ errors
                py::dict err_update;
                err_update["busy"] = false;
                err_update["status_message"] = "C++ Error Occurred";
                err_update["error"] = py::str(e.what());
                this->state_manager->update(err_update);
            }

            // Clean up the allocated Python objects while we still hold the GIL
            delete t_args;
        });

        return true;
    }
};

// --- NEW HPC EXTENSIONS ---

/**
 * AlignedBuffer: Manages dynamic memory with cache-line alignment (64-byte).
 * This aids L1/L2/L3 cache efficiency and prepares data for SIMD instructions.
 */
class AlignedBuffer {
private:
    size_t _size;
    double* _data;

public:
    AlignedBuffer(size_t n) : _size(n) {
        // Align to 64 bytes (standard cache line size)
        _data = static_cast<double*>(_aligned_malloc(n * sizeof(double), 64));
        if (!_data) throw std::bad_alloc();
        std::fill(_data, _data + n, 0.0);
    }

    ~AlignedBuffer() {
        if (_data) _aligned_free(_data);
    }

    void set_value(size_t index, double val) {
        if (index >= _size) throw std::out_of_range("Buffer overflow");
        _data[index] = val;
    }

    double get_value(size_t index) const {
        if (index >= _size) throw std::out_of_range("Buffer access out of bounds");
        return _data[index];
    }

    size_t size() const { return _size; }
};

/**
 * ParallelTaskEngine: Provides multithreading capabilities for heavy computations.
 * Uses a pattern that releases the Python GIL to allow true CPU-bound parallelism.
 */
class ParallelTaskEngine {
public:
    ParallelTaskEngine() = default;

    // Example of a parallel compute operation (Vector Addition)
    // Releasing the GIL is the key for HPC performance in Python modules
    void parallel_add(std::shared_ptr<AlignedBuffer> a, std::shared_ptr<AlignedBuffer> b, std::shared_ptr<AlignedBuffer> res) {
        size_t n = a->size();
        if (b->size() != n || res->size() != n) throw std::runtime_error("Buffer size mismatch");

        {
            py::gil_scoped_release release; // Drop the GIL for true multithreading
            
            unsigned int num_threads = std::thread::hardware_concurrency();
            std::vector<std::thread> workers;
            size_t chunk_size = n / num_threads;

            for (unsigned int i = 0; i < num_threads; ++i) {
                size_t start = i * chunk_size;
                size_t end = (i == num_threads - 1) ? n : (i + 1) * chunk_size;

                workers.emplace_back([start, end, a, b, res]() {
                    for (size_t j = start; j < end; ++j) {
                        res->set_value(j, a->get_value(j) + b->get_value(j));
                    }
                });
            }

            for (auto& t : workers) {
                if (t.joinable()) t.join();
            }
        } // GIL is re-acquired here automatically
    }

    unsigned int get_core_count() {
        return std::thread::hardware_concurrency();
    }
};

// --- END HPC EXTENSIONS ---

// Python Module Binding
PYBIND11_MODULE(DAC_COMPUTE_HPC_Engine, m) {
    m.doc() = "DAC Compute HPC Engine for Grasshopper Rhino 8";

    // Bind StateManager
    py::class_<StateManager, std::shared_ptr<StateManager>>(m, "StateManager")
        .def(py::init<>())
        .def("get_state", &StateManager::get_state)
        .def("update", &StateManager::update)
        .def("is_busy", &StateManager::is_busy)
        .def("reset", &StateManager::reset);

    // Bind AsyncRunner
    py::class_<AsyncRunner>(m, "AsyncRunner")
        .def(py::init<>())
        .def_property_readonly("state_manager", &AsyncRunner::get_state_manager)
        .def("run", &AsyncRunner::run);

    // Bind New HPC AlignedBuffer
    py::class_<AlignedBuffer, std::shared_ptr<AlignedBuffer>>(m, "AlignedBuffer")
        .def(py::init<size_t>())
        .def("set_value", &AlignedBuffer::set_value)
        .def("get_value", &AlignedBuffer::get_value)
        .def("size", &AlignedBuffer::size);

    // Bind New HPC ParallelTaskEngine
    py::class_<ParallelTaskEngine>(m, "ParallelTaskEngine")
        .def(py::init<>())
        .def("parallel_add", &ParallelTaskEngine::parallel_add)
        .def("get_core_count", &ParallelTaskEngine::get_core_count);
}