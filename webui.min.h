// Restricted WebUI C header for FfiSharp.
//
// This is a deliberately minimal subset of the real `include/webui.h`,
// containing only the declarations preon uses. FfiSharp parses a restricted
// C grammar (no unions, no bitfields, no variadics, no enums) and maps the
// declarations to a dynamically callable .NET API via libffi.
//
// Notes:
//   * `bool` is not a native FfiSharp primitive, so it is typedef'd to the
//     C99-compatible `unsigned char` (what stdbool.h provides).
//   * `webui_event_t` is only ever passed by pointer; its fields are never
//     accessed from managed code (webui_get_*/webui_return_* do that work).
//   * `size_t` is a built-in FfiSharp typedef (unsigned long on LP64,
//     unsigned long long on LLP64).

typedef unsigned char bool;

typedef struct webui_event_t {
    size_t window;
    size_t event_type;
    char* element;
    size_t event_number;
    size_t bind_id;
    size_t client_id;
    size_t connection_id;
    char* cookies;
} webui_event_t;

typedef void (*webui_event_callback)(webui_event_t* e);
typedef const void* (*webui_file_handler_callback)(const char* filename, int* length);
typedef bool (*webui_close_handler_callback)(size_t window);

// -- Window lifecycle -------------------------------------------------------
size_t webui_new_window(void);
size_t webui_bind(size_t window, const char* element, void (*func)(webui_event_t* e));
bool webui_show(size_t window, const char* content);
bool webui_show_wv(size_t window, const char* content);
bool webui_show_browser(size_t window, const char* content, size_t browser);
void webui_wait(void);
void webui_exit(void);
void webui_close(size_t window);
void webui_destroy(size_t window);
void webui_clean(void);
bool webui_is_shown(size_t window);

// -- Serving / memory -------------------------------------------------------
void webui_set_file_handler(size_t window, const void* (*handler)(const char* filename, int* length));
const char* webui_get_mime_type(const char* path);
void* webui_malloc(size_t size);

// -- Close handling ---------------------------------------------------------
void webui_set_close_handler_wv(size_t window, bool (*close_handler)(size_t window));
void webui_run(size_t window, const char* script);
bool webui_script(size_t window, const char* script, size_t timeout, char* buffer, size_t buffer_length);

// -- Window configuration ---------------------------------------------------
void webui_set_size(size_t window, unsigned int width, unsigned int height);
void webui_set_minimum_size(size_t window, unsigned int width, unsigned int height);
void webui_set_position(size_t window, unsigned int x, unsigned int y);
void webui_set_center(size_t window);
void webui_set_resizable(size_t window, bool status);
void webui_minimize(size_t window);
void webui_maximize(size_t window);
void webui_set_hide(size_t window, bool status);
bool webui_set_root_folder(size_t window, const char* path);

// -- Icon -------------------------------------------------------------------
void webui_set_icon(size_t window, const char* icon, const char* icon_type);
void webui_set_icon_file(size_t window, const char* path);

// -- Event accessors --------------------------------------------------------
size_t webui_get_count(webui_event_t* e);
const char* webui_get_string(webui_event_t* e);
const char* webui_get_string_at(webui_event_t* e, size_t index);
long long int webui_get_int(webui_event_t* e);
long long int webui_get_int_at(webui_event_t* e, size_t index);
double webui_get_float(webui_event_t* e);
double webui_get_float_at(webui_event_t* e, size_t index);
bool webui_get_bool(webui_event_t* e);
bool webui_get_bool_at(webui_event_t* e, size_t index);

// -- Event responses --------------------------------------------------------
void webui_return_int(webui_event_t* e, long long int n);
void webui_return_float(webui_event_t* e, double f);
void webui_return_string(webui_event_t* e, const char* s);
void webui_return_bool(webui_event_t* e, bool b);
