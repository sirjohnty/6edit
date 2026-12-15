# 6edit - A multi purpose GTA VI Launcher/Tool

All text is human written.

Welcome to 6edit - a multi purpose launcher and toolset that has been designed to make managing your GTA VI experience as simple as possible.

I initially planned this tool as a simple save-game manager to make the process of transferring save files between platforms easier, however I decided to expand the program to include more functions such as launching various versions of the game, individual save file editing and more.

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
