.PHONY: all linux win clean test package-all

# Hakemistot
DIST_DIR := ./dist
LINUX_OUT := $(DIST_DIR)/linux
WIN_OUT := $(DIST_DIR)/windows

# Yleiset publish-liput
COMMON_FLAGS := -c Release --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

all: package-all

test:
	dotnet run -- --run-tests

clean:
	rm -f $(DIST_DIR)/*.tar.gz $(DIST_DIR)/*.zip
	rm -rf $(DIST_DIR) bin obj

linux: test
	@echo "==> Building Linux single-file binary..."
	dotnet publish -r linux-x64 $(COMMON_FLAGS) -o $(LINUX_OUT)
	@echo "==> Packaging Linux archive..."
	tar -czvf dist/QuickBackup-linux-x64.tar.gz -C dist/linux QuickBackup
	@echo "Linux build and archive ready: dist/QuickBackup-linux-x64.tar.gz"

win: test
	@echo "==> Building Windows single-file executable..."
	dotnet publish -r win-x64 $(COMMON_FLAGS) -o $(WIN_OUT)
	@echo "==> Packaging Windows zip archive..."
	cd dist/windows && zip -9 ../QuickBackup-win-x64.zip QuickBackup.exe && cd ../..
	@echo "Windows build and archive ready: dist/QuickBackup-win-x64.zip"

package-all: clean linux win
	@echo "==> All distribution binaries and archives built successfully in $(DIST_DIR)/"
