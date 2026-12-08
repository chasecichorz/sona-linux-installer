{
  description = "Sona Linux Installer: install Sona from Windows, with no USB stick";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-unstable";

  outputs = { self, nixpkgs }:
    let
      system = "x86_64-linux";
      pkgs = nixpkgs.legacyPackages.${system};
      dotnet = pkgs.dotnet-sdk_8;

      # The one NuGet package the build needs: the .NET Framework 4.8
      # reference assemblies, so a Windows program can be compiled on Linux.
      refs = pkgs.fetchurl {
        name = "microsoft.netframework.referenceassemblies.net48.1.0.3.nupkg";
        url = "https://www.nuget.org/api/v2/package/Microsoft.NETFramework.ReferenceAssemblies.net48/1.0.3";
        sha256 = "18h4265rn5dy5d1igddsz1ilygcyyj4id4cn2qsr3sz7722k8zla";
      };

      dotnetEnv = ''
        export HOME=$TMPDIR DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
        mkdir -p $TMPDIR/nuget
        cp ${refs} $TMPDIR/nuget/microsoft.netframework.referenceassemblies.net48.1.0.3.nupkg
      '';
    in
    {
      # nix build: result/SonaLinuxInstaller.exe
      packages.${system}.default = pkgs.stdenvNoCC.mkDerivation {
        pname = "sona-linux-installer";
        version = "0.1.0";
        src = self;
        nativeBuildInputs = [ dotnet ];
        buildPhase = ''
          ${dotnetEnv}
          dotnet restore SonaLinuxInstaller.csproj --source $TMPDIR/nuget -p:EnableWindowsTargeting=true
          dotnet build SonaLinuxInstaller.csproj -c Release --no-restore -p:EnableWindowsTargeting=true
        '';
        installPhase = ''
          mkdir -p $out
          cp bin/Release/SonaLinuxInstaller.exe $out/
          sha256sum $out/SonaLinuxInstaller.exe | sed 's| .*/|  |' > $out/SonaLinuxInstaller.exe.sha256
        '';
      };

      # nix flake check: the tests of the parts that need no Windows.
      checks.${system}.tests = pkgs.stdenvNoCC.mkDerivation {
        name = "sona-linux-installer-tests";
        src = self;
        nativeBuildInputs = [ dotnet pkgs.mkpasswd pkgs.python3 ];
        buildPhase = ''
          ${dotnetEnv}
          cd tests
          dotnet run -c Release -- 2>&1 | tee $TMPDIR/out.txt
          grep -q " 0 failed" $TMPDIR/out.txt
        '';
        installPhase = "cp $TMPDIR/out.txt $out";
      };

      devShells.${system}.default = pkgs.mkShell {
        packages = [ dotnet pkgs.mkpasswd pkgs.python3 pkgs.xorriso ];
        DOTNET_CLI_TELEMETRY_OPTOUT = "1";
        DOTNET_NOLOGO = "1";
      };
    };
}
