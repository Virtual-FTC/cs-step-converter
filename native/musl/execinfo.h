// Alpine Linux's C library (musl) doesn't have this file. OpenCASCADE only uses it to print where it crashed, which it now leaves out.
#pragma once
static inline int backtrace(void**, int) { return 0; }
static inline char** backtrace_symbols(void* const*, int) { return nullptr; }
