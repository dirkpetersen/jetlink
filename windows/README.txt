Jetlink for Windows: the comma's big driving model on this PC, over USB
=======================================================================

Needs Windows 11, 64-bit, an NVIDIA GPU (RTX 20 series or newer) with driver
580 or newer, and a USB 3 port. This is a test build. The programs are not
signed. If Windows or the PC's security software refuses one, stop and ask who
manages the PC.

1. FILES TO ADD (not in this zip)

   a. NVIDIA's TensorRT 11.3.0.99. Make the folder lib\tensorrt here, beside
      bin, and copy these files into it:
          nvinfer_11.dll
          nvinfer_plugin_11.dll
          nvonnxparser_11.dll
          nvinfer_builder_resource_sm86_11.dll   (RTX 30 series; other GPUs have another number)
      From: the folder server\lib\tensorrt of the earlier server test, or
      NVIDIA's Python package tensorrt_cu13_libs 11.3.0.99 for win_amd64 (a
      .whl file is a zip).

   b. The model and its plan, so the first start does not build for minutes.
      Copy from the folder "cache" of the earlier server test to
      %LOCALAPPDATA%\jetlink (paste that into Explorer's address bar; make the
      folder if it is not there):
          engines            (the .plan and its .json)
          models             (the .onnx)
          last-loaded.json   (so the model loads at the start)
      A plan works only with the same GPU and the same TensorRT. Without one
      the server builds it when the comma asks for the model.

2. THE USB DRIVER (once, needs an administrator)

   Plug the comma in, parked, with Settings > Models > Jetlink on USB. Get
   Zadig from https://zadig.akeo.ie. Options > List All Devices, choose
   "jetlink", check that USB ID says 1209 0001, choose WinUSB, Install Driver.
   To undo it: Device Manager, the jetlink device, Uninstall device, and tick
   the box that deletes the driver.

3. START

   Start bin\JetlinkTray.exe. Leave it in bin: it needs the files beside it.
   Its icon is in the taskbar's corner:
      yellow   starting, loading the model, or waiting for the comma
      green    frames arrive and are on time
      red      a problem; the menu says which (right-click)
   No driver, or another program using the comma: red, "The comma cannot be
   opened". "The server stopped by itself": Open log says why; most often
   lib\tensorrt or the NVIDIA driver is missing.

   Windows' firewall may ask about jetlink-server the first time. Cancel is
   right: the status page then opens on this PC only, and USB does not need it.

   Use the charger and leave the lid open. Quit from the menu.
   The log is %LOCALAPPDATA%\Jetlink\tray.log.
