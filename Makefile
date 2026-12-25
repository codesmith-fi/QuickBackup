.PHONY: all linux win clean test package-all

# Hakemistot
DIST_DIR := ./dist
LINUX_OUT := $(DIST_DIR)/linux
WIN_OUT := $(DIST_DIR)/windows

# Versionumero: make VERSION=1.30 (oletus tulee QuickBackup.csproj:sta)
VERSION ?= $(shell dotnet msbuild QuickBackup.csproj -getProperty:Version)
LINUX_PKG = $(DIST_DIR)/QuickBackup-linux-x64-$(VERSION).tar.gz
WIN_PKG = $(DIST_DIR)/QuickBackup-win-x64-$(VERSION).zip

# Yleiset publish-liput
COMMON_FLAGS := -c Release --self-contained true -p:Version=$(VERSION) -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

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
	tar -czvf $(LINUX_PKG) -C $(LINUX_OUT) QuickBackup -C $(CURDIR) README.md
	@echo "Linux build and archive ready: $(LINUX_PKG)"

win: test
	@echo "==> Building Windows single-file executable..."
	dotnet publish -r win-x64 $(COMMON_FLAGS) -o $(WIN_OUT)
	@echo "==> Packaging Windows zip archive..."
	rm -f $(WIN_PKG)
	zip -9 -j $(WIN_PKG) $(WIN_OUT)/QuickBackup.exe README.md
	@echo "Windows build and archive ready: $(WIN_PKG)"

package-all: clean linux win
	@echo "==> All distribution binaries and archives built successfully in $(DIST_DIR)/"
