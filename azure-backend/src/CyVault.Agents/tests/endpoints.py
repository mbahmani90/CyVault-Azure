"""The app's endpoints as Azure Functions finds them, by function name.

Asked for once, here: get_functions() refuses to run a second time.
"""

import function_app

ENDPOINTS = {function.get_function_name(): function for function in function_app.app.get_functions()}
