; Zusätzliche Verknüpfungen: Studios direkt starten
!macro customInstall
  CreateShortCut "$DESKTOP\GTA Tool - Vehicle Studio.lnk" "$INSTDIR\GTA Tool.exe" "--vehicle-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Vehicle Studio.lnk" "$INSTDIR\GTA Tool.exe" "--vehicle-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Clothing Studio.lnk" "$INSTDIR\GTA Tool.exe" "--clothing-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Clothing Studio.lnk" "$INSTDIR\GTA Tool.exe" "--clothing-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - MLO Studio.lnk" "$INSTDIR\GTA Tool.exe" "--mlo-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - MLO Studio.lnk" "$INSTDIR\GTA Tool.exe" "--mlo-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Animation Studio.lnk" "$INSTDIR\GTA Tool.exe" "--anim-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Animation Studio.lnk" "$INSTDIR\GTA Tool.exe" "--anim-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Prop Studio.lnk" "$INSTDIR\GTA Tool.exe" "--prop-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Prop Studio.lnk" "$INSTDIR\GTA Tool.exe" "--prop-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Weapon Studio.lnk" "$INSTDIR\GTA Tool.exe" "--weapon-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Weapon Studio.lnk" "$INSTDIR\GTA Tool.exe" "--weapon-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Animal Studio.lnk" "$INSTDIR\GTA Tool.exe" "--animal-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Wheel Studio.lnk" "$INSTDIR\GTA Tool.exe" "--wheel-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Animal Studio.lnk" "$INSTDIR\GTA Tool.exe" "--animal-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Wheel Studio.lnk" "$INSTDIR\GTA Tool.exe" "--wheel-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Island Studio.lnk" "$INSTDIR\GTA Tool.exe" "--island-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Island Studio.lnk" "$INSTDIR\GTA Tool.exe" "--island-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Tattoo Studio.lnk" "$INSTDIR\GTA Tool.exe" "--tattoo-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Tattoo Studio.lnk" "$INSTDIR\GTA Tool.exe" "--tattoo-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Hair Studio.lnk" "$INSTDIR\GTA Tool.exe" "--hair-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Ped Studio.lnk" "$INSTDIR\GTA Tool.exe" "--ped-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Ped Studio.lnk" "$INSTDIR\GTA Tool.exe" "--ped-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Map Studio.lnk" "$INSTDIR\GTA Tool.exe" "--map-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Hair Studio.lnk" "$INSTDIR\GTA Tool.exe" "--hair-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Map Studio.lnk" "$INSTDIR\GTA Tool.exe" "--map-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$DESKTOP\GTA Tool - Server-Check.lnk" "$INSTDIR\GTA Tool.exe" "--check-studio" "$INSTDIR\GTA Tool.exe" 0
  CreateShortCut "$SMPROGRAMS\GTA Tool - Server-Check.lnk" "$INSTDIR\GTA Tool.exe" "--check-studio" "$INSTDIR\GTA Tool.exe" 0
!macroend

!macro customUnInstall
  Delete "$DESKTOP\GTA Tool - Island Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Island Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Tattoo Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Tattoo Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Hair Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Ped Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Ped Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Map Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Hair Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Map Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Server-Check.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Server-Check.lnk"
  Delete "$DESKTOP\GTA Tool - Weapon Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Weapon Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Animal Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Wheel Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Animal Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Wheel Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Prop Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Prop Studio.lnk"
  Delete "$DESKTOP\GTA Tool - MLO Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - MLO Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Animation Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Animation Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Vehicle Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Vehicle Studio.lnk"
  Delete "$DESKTOP\GTA Tool - Clothing Studio.lnk"
  Delete "$SMPROGRAMS\GTA Tool - Clothing Studio.lnk"
!macroend
