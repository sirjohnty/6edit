# 6edit - A multi purpose GTA VI Launcher/Tool

All text is human written.

Welcome to 6edit - a multi purpose launcher and toolset that has been designed to make managing your GTA VI experience as simple as possible.

I initially planned this tool as a simple save-game manager to make the process of transferring save files between platforms easier, however I decided to expand the program to include more functions such as launching various versions of the game, individual save file editing and more.

## Requirements for 0.5.1

The current build targets **Windows 11 24H2 (build 26100) or newer, x64**.

On a fresh Windows installation, install these Microsoft runtimes:

| Requirement | Version / architecture | Download |
| --- | --- | --- |
| .NET Runtime | **10.0.x, Windows x64** — install the latest available 10.0 update | [Microsoft .NET 10 downloads](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) — choose **.NET Runtime → Windows → x64** |
| Windows App Runtime | **2.7.2, x64**, or a newer servicing update in the **2.7** series | [2.7.2 x64 installer](https://aka.ms/windowsappsdk/2.7/2.7.2/windowsappruntimeinstall-x64.exe) · [Microsoft download page](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads) |
| Microsoft Visual C++ Redistributable | **v14, x64** — latest supported version | [x64 installer](https://aka.ms/vc14/vc_redist.x64.exe) · [Microsoft download page](https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist) |

The **.NET Desktop Runtime 10.0 x64** also includes the required .NET Runtime; either one is sufficient. The .NET SDK, Visual Studio and Windows SDK are only needed for development, not to run the release.

When opened through the root `6edit.exe`, the .NET host prompts if .NET is missing. Once .NET is available, 6edit checks Visual C++ and the Windows App Runtime before opening the main window. Missing or unusable runtimes produce an offer to open the official Microsoft download, followed by a Retry/Cancel prompt. Install the runtime yourself, then choose Retry. The check does not install software automatically.

For **Xbox cloud saves**, also install the [Xbox app for Windows](https://www.xbox.com/apps/xbox-app-for-pc), sign in with the account used on your console, and have an internet connection. The Xbox app is not needed for the launcher or local PC save management.

Extract the entire release ZIP before running `6edit.exe`. Keep `6edit.ini` and the `6edit-data` folder beside the executable. The game itself must be installed separately.

## What are the goals of 6edit?
- Provide a simple way to launch any PC recomp the user has installed
- Make managing save files between platforms as simple as possible
- Future plans to include a basic mod manager

## Disclaimers

For source review, download verification and testing guidance, see [How to check 6edit before using it](SAFETY.md).

- Always back up your saves and be careful especially when modifying saves for xbox
- AI tools were used to assist in the development process (user interface excluded)
- The program is a work in progress so there may be bugs


## Instructions
Download the program to a folder of your choice and open "6edit.exe". You will be brought to the launcher screen. Here you can add any version of the game you would like to quickly launch it from the program.

Clicking saves opens the save manager screen.

<img width="230" height="158" alt="image" src="https://github.com/user-attachments/assets/8d2f9b79-357f-402d-99ac-85ccce41fd02" />

At first you will be prompted to select a source for your saves. Currently the program supports PC recomps and Xbox Series X|S. You will then be prompted to select a folder containing your save files (typically in each runner's folder). You do not need to search for the saves folder, as the program should automatically find them if you pick the base runner's folder. 

<img width="1152" height="771" alt="image" src="https://github.com/user-attachments/assets/8017f799-077a-46f0-9f38-261dc94104aa" />

You will then be greeted with the save list. Here you can perform various functions on each save file when right clicked such as replacing, exporting, deleting, as well as basic editing functions.

<img width="625" height="275" alt="image" src="https://github.com/user-attachments/assets/42eb0549-7e74-4c61-ac07-9b1d36ddb0fc" />

- Exporting a save will create a singular .dat file you can save to any location on your PC.
- Replacing a save opens a file browser to pick a .dat file which then replaces said slot.
- Deleting deletes the save (shocker).

Basic editing functions also exist for testing purposes however they will be expanded in the future. The edit option in the hamburger menu opens a file browser to perform editing functions on a file of your choice.

## Xbox Integration
6edit supports managing of Xbox game saves as well. To do this, you first must have the xbox app open and signed in with the account you want to manage saves on.
If a connection is successful you will get this warning message

<img width="494" height="247" alt="image" src="https://github.com/user-attachments/assets/cf6fc54e-2d36-4707-89ae-2d05123b2d69" />

The program will then download your xbox saves to a temporary folder to ensure that nothing changes on the cloud side until you are ready. 

<img width="943" height="710" alt="image" src="https://github.com/user-attachments/assets/b7b55424-a876-4aa3-872e-d2135b56593b" />

From here, you should be able to perform operations on your saves like you would with a folder source. When you are finished, click the upload button to send the saves back to xbox cloud storage.
