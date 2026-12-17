Optional Model weights for OptiScaler-F5 (Neural Rendering)
==========================================================

What this is
------------
Extra "Model weights" sets for the Neural Rendering (DLSS-NR) part of the OptiScaler menu. They are fine-tuned from
NVIDIA's model. They are not made, endorsed or supported by NVIDIA.

Each file here holds only what the set changed compared with the weights inside NVIDIA's own nvngx_dlssnr.dll on your
PC. OptiScaler adds the two together in memory, so the zip contains none of NVIDIA's weights and a set does nothing
without that DLL.

What you need
-------------
- The stock NVIDIA nvngx_dlssnr.dll, exactly version 310.9.16. A game or the NVIDIA driver may ship another version;
  with another version the sets are not used and the DLL's own weights run.
- An OptiScaler-F5 release that has these Model weights sets (this one or newer). An older OptiScaler still lists the
  set but does not use it.
- DirectX 12 and Vulkan games. DirectX 11 games only when they are bridged to DirectX 12.
- Windows 8 or newer. Not tested on Linux / Proton.
- The sets work for Preset B (and Default, which runs the same model).

The sets
--------
RealPhoto-R7-EMA500
  Preset B (the default Neural Rendering model) fine-tuned from NVIDIA's model. Trained in part on photos from the
  Flickr-Faces-HQ (FFHQ) dataset by NVIDIA (CC BY-NC-SA 4.0, https://github.com/NVlabs/ffhq-dataset), changed for
  training; the set contains no photos. For non-commercial use only. On dark games it lifts
  the darkest areas a little compared with NVIDIA's model.

StrongB-FF7R-1250
  Preset B (the default Neural Rendering model) fine-tuned from NVIDIA's model. Made for Final Fantasy VII
  Rebirth; other games may look different.

Install
-------
Unzip into the game's OptiScaler folder. The zip already holds the nr_weights folder, so you get
OptiScaler\nr_weights\<set name>\... (and this README and the checksums in OptiScaler\nr_weights).

Pick a set
----------
In the OptiScaler menu: Neural Rendering > Passes, card "Model weights (all passes)", list "Preset B weights" (with
kernel sets installed the list is on the Kernels page). Choose the set. Neural Rendering is rebuilt with it (a short hitch). The set is read, added to the DLL's weights and kept when
Neural Rendering starts: about 0.7 seconds the first time, and about 110 MB of RAM for each set you try, until the game
closes.

Check that it is used
---------------------
If a set cannot be used, an amber line appears under the list, starting with "Not in use:", and says why. With a
different nvngx_dlssnr.dll version it reads "Not in use: the set has no file made for this nvngx_dlssnr.dll. The DLL's
own weights run." With a 310.8 DLL (no Preset B model) it says so too.
For more detail set LogToFile=true in the [Log] section of OptiScaler.ini and look for the lines with "weights" in
OptiScaler.log: they say "served" with the file, or why the DLL's own weights were used.

Remove a set
------------
Choose "Stock (the DLL's own)" in the same list, and/or delete the set's folder from OptiScaler\nr_weights.

Check the download
------------------
Model-Weights-SHA256SUMS.txt lists the SHA-256 of every file in the zip (paths from the OptiScaler folder).
