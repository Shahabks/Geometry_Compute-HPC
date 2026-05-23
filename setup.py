from setuptools import setup, Extension
import pybind11

ext_modules = [
    Extension(
        "DAC_COMPUTE_HPC_Engine",  
        ["DAC_COMPUTE_HPC_Engine.cpp"], 
        include_dirs=[pybind11.get_include()],
        language="c++",
        extra_compile_args=["/std:c++17", "/O2"]
    ),
]

setup(
    name="DAC_COMPUTE_HPC_Engine",
    ext_modules=ext_modules,
)