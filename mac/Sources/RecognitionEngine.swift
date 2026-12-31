import Foundation
import CoreGraphics
import ApplicationServices
import Vision
import CoreImage

enum DetectionOutcome {
    case foundButton
    case alreadySignedIn
    case notFound
}

struct DetectionResult {
    let outcome: DetectionOutcome
    let screenPoint: CGPoint
    let source: String
    let detail: String
    let axElement: AXUIElement?
    let uiReady: Bool

    init(outcome: DetectionOutcome, screenPoint: CGPoint, source: String, detail: String, axElement: AXUIElement? = nil, uiReady: Bool = false) {
        self.outcome = outcome
        self.screenPoint = screenPoint
        self.source = source
        self.detail = detail
        self.axElement = axElement
        self.uiReady = uiReady
    }
}

private struct OcrTextHit {
    let text: String
    let screenCenter: CGPoint
}

enum IncentivePageStatus {
    case notLoaded
    case alreadySignedIn
    case needsCheckIn
}

struct IncentiveCheckResult {
    let status: IncentivePageStatus
    let signButton: AXUIElement?
    let signButtonPoint: CGPoint
    let detail: String

    init(status: IncentivePageStatus, signButton: AXUIElement? = nil, signButtonPoint: CGPoint = .zero, detail: String = "") {
        self.status = status
        self.signButton = signButton
        self.signButtonPoint = signButtonPoint
        self.detail = detail
    }
}

enum RecognitionEngine {
    static func computeBottomLeftRoi(_ winRect: CGRect) -> CGRect {
        let roiW = min(winRect.width, max(420, winRect.width * 0.44))
        let roiH = min(winRect.height, max(400, winRect.height * 0.50))
        return CGRect(
            x: winRect.origin.x,
            y: winRect.origin.y + winRect.height - roiH,
            width: roiW,
            height: roiH
        )
    }

    static func detectDoubao(window: TargetWindowInfo) -> DetectionResult {
        let roi = computeBottomLeftRoi(window.bounds)

        // 1. Try macOS Accessibility (AXUIElement) tree first
        let axRes = tryDetectByAccessibility(pid: window.ownerPID, roi: roi)
        if axRes.outcome != .notFound {
            return axRes
        }

        // 2. Fallback to Apple native Vision OCR on Bottom-Left ROI
        guard let cgImage = MacAutomation.captureRegion(roi) else {
            return DetectionResult(outcome: .notFound, screenPoint: .zero, source: "Vision", detail: "无法截取窗口画面（请确认已授予屏幕录制权限）")
        }

        let normalHits = runVisionOcr(image: cgImage, roi: roi)
        if let res = evaluateHits(normalHits, sourcePrefix: "Vision-OCR") {
            return res
        }

        // 3. Secondary inverted pass for high-contrast colored/dark buttons
        if let inverted = invertImage(cgImage) {
            let invHits = runVisionOcr(image: inverted, roi: roi)
            let merged = normalHits + invHits
            if let res = evaluateHits(merged, sourcePrefix: "Vision-反色OCR") {
                return res
            }
        }

        let sawCard = normalHits.first { isDoubaoCardText($0.text) }
        let uiReady = axRes.uiReady || sawCard != nil || normalHits.contains { isDoubaoUiReadyText($0.text) }
        return DetectionResult(
            outcome: .notFound,
            screenPoint: .zero,
            source: "Vision",
            detail: sawCard != nil
                ? "看到卡片[\(sawCard!.text)]但未识别到签到按钮"
                : (uiReady ? "豆包界面已加载，等待签到卡片弹出" : "豆包页面仍在加载中"),
            uiReady: uiReady
        )
    }

    private static func evaluateHits(_ hits: [OcrTextHit], sourcePrefix: String) -> DetectionResult? {
        // Check if already signed in
        for h in hits {
            if isDoubaoAlreadySignedText(h.text) {
                return DetectionResult(
                    outcome: .alreadySignedIn,
                    screenPoint: .zero,
                    source: sourcePrefix,
                    detail: "检测到已签到状态(\(h.text))",
                    uiReady: true
                )
            }
        }

        let cardAnchor = hits.first { isDoubaoCardText($0.text) }
        if let btn = findBestButton(in: hits, anchor: cardAnchor) {
            let cardDesc = cardAnchor != nil ? "，卡片[\(cardAnchor!.text)]" : ""
            return DetectionResult(
                outcome: .foundButton,
                screenPoint: btn.screenCenter,
                source: sourcePrefix,
                detail: "识别到按钮[\(btn.text)]\(cardDesc)",
                uiReady: true
            )
        }
        return nil
    }

    private static func runVisionOcr(image: CGImage, roi: CGRect) -> [OcrTextHit] {
        var hits: [OcrTextHit] = []
        let request = VNRecognizeTextRequest { req, _ in
            guard let observations = req.results as? [VNRecognizedTextObservation] else { return }
            for obs in observations {
                guard let candidate = obs.topCandidates(1).first else { continue }
                let clean = cleanText(candidate.string)
                if clean.isEmpty { continue }

                // Vision boundingBox is normalized [0..1] with bottom-left origin.
                // Convert to global display points (top-left origin).
                let box = obs.boundingBox
                let cxNorm = box.origin.x + box.size.width / 2.0
                let cyNormFromTop = 1.0 - (box.origin.y + box.size.height / 2.0)

                let screenPt = CGPoint(
                    x: roi.origin.x + cxNorm * roi.size.width,
                    y: roi.origin.y + cyNormFromTop * roi.size.height
                )
                hits.append(OcrTextHit(text: clean, screenCenter: screenPt))
            }
        }
        request.recognitionLevel = .accurate
        request.recognitionLanguages = ["zh-Hans", "zh-Hant", "en-US"]
        request.usesLanguageCorrection = true

        let handler = VNImageRequestHandler(cgImage: image, options: [:])
        try? handler.perform([request])
        return hits
    }

    private static func invertImage(_ cgImage: CGImage) -> CGImage? {
        let ciImage = CIImage(cgImage: cgImage)
        guard let filter = CIFilter(name: "CIColorInvert") else { return nil }
        filter.setValue(ciImage, forKey: kCIInputImageKey)
        guard let output = filter.outputImage else { return nil }
        let ctx = CIContext(options: nil)
        return ctx.createCGImage(output, from: output.extent)
    }

    static func tryPressAxElement(_ el: AXUIElement?) -> Bool {
        guard let el = el else { return false }
        var cur: AXUIElement? = el
        for _ in 0..<3 {
            guard let node = cur else { break }
            if AXUIElementPerformAction(node, kAXPressAction as CFString) == .success {
                return true
            }
            var parentVal: CFTypeRef?
            if AXUIElementCopyAttributeValue(node, kAXParentAttribute as CFString, &parentVal) == .success,
               let p = parentVal {
                cur = (p as! AXUIElement)
            } else {
                break
            }
        }
        return false
    }

    static func inspectIncentivePage(pid: pid_t) -> IncentiveCheckResult {
        guard Permissions.isAccessibilityTrusted(prompt: false) else {
            return IncentiveCheckResult(status: .notLoaded)
        }
        let appEl = AXUIElementCreateApplication(pid)
        var winVal: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXMainWindowAttribute as CFString, &winVal) == .success,
              let winObj = winVal else {
            return IncentiveCheckResult(status: .notLoaded)
        }

        let rootWin = winObj as! AXUIElement
        var queue: [(AXUIElement, Int)] = [(rootWin, 0)]
        var visited = 0
        let maxVisit = 2500
        let maxDepth = 20

        var dailyRect: CGRect?
        var sawIncentiveDoc = false
        var buttons: [(AXUIElement, String, Bool, CGRect)] = []

        while !queue.isEmpty && visited < maxVisit {
            let (el, depth) = queue.removeFirst()
            visited += 1

            let role = copyStringAttr(el, kAXRoleAttribute as CFString)
            let title = cleanText(copyStringAttr(el, kAXTitleAttribute as CFString))
            let desc = cleanText(copyStringAttr(el, kAXDescriptionAttribute as CFString))
            let val = cleanText(copyStringAttr(el, kAXValueAttribute as CFString))
            let text = !title.isEmpty ? title : (!desc.isEmpty ? desc : val)

            if text.contains("免费用豆包工作") || text.contains("做任务领额度") || text.contains("累计获得额度") {
                sawIncentiveDoc = true
            }

            if text == "每日签到", let frame = copyElementFrame(el), frame.width > 10, frame.height > 8 {
                dailyRect = frame
            }

            if role == (kAXButtonRole as String), let frame = copyElementFrame(el), frame.width > 10, frame.height > 10 {
                let enabled = copyBoolAttr(el, kAXEnabledAttribute as CFString, defaultValue: true)
                buttons.append((el, text, enabled, frame))
            }

            if depth < maxDepth {
                var childrenVal: CFTypeRef?
                if AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &childrenVal) == .success,
                   let children = childrenVal as? [AXUIElement] {
                    for child in children {
                        queue.append((child, depth + 1))
                    }
                }
            }
        }

        guard let dRect = dailyRect else {
            return IncentiveCheckResult(
                status: .notLoaded,
                detail: sawIncentiveDoc ? "任务页已打开，等待「每日签到」条目加载..." : "尚未打开「免费用豆包工作」页面"
            )
        }

        for (btnEl, btnName, isEnabled, bRect) in buttons {
            let dy = abs(bRect.midY - dRect.midY)
            if dy <= 55 && bRect.minX > dRect.minX + 80 {
                if isDoubaoAlreadySignedText(btnName) || btnName.contains("已完成") || !isEnabled {
                    return IncentiveCheckResult(status: .alreadySignedIn, detail: "官方任务页确认「每日签到」状态为[\(btnName)]")
                }
                if btnName.contains("签到") || btnName.contains("领") || btnName.contains("去完成") {
                    return IncentiveCheckResult(
                        status: .needsCheckIn,
                        signButton: btnEl,
                        signButtonPoint: CGPoint(x: bRect.midX, y: bRect.midY),
                        detail: "官方任务页发现可点击按钮[\(btnName)]"
                    )
                }
            }
        }

        return IncentiveCheckResult(status: .alreadySignedIn, detail: "官方「免费用豆包工作」任务页确认：今日「每日签到」已完成")
    }

    static func findBottomLeftProfileButton(pid: pid_t, winRect: CGRect) -> (AXUIElement, CGPoint)? {
        guard Permissions.isAccessibilityTrusted(prompt: false) else { return nil }
        let appEl = AXUIElementCreateApplication(pid)
        var winVal: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXMainWindowAttribute as CFString, &winVal) == .success,
              let winObj = winVal else { return nil }

        let rootWin = winObj as! AXUIElement
        var queue: [(AXUIElement, Int)] = [(rootWin, 0)]
        var visited = 0
        var best: (AXUIElement, CGPoint)?
        var bestScore: CGFloat = -1

        while !queue.isEmpty && visited < 450 {
            let (el, depth) = queue.removeFirst()
            visited += 1

            let role = copyStringAttr(el, kAXRoleAttribute as CFString)
            if role == (kAXButtonRole as String), let r = copyElementFrame(el) {
                let title = cleanText(copyStringAttr(el, kAXTitleAttribute as CFString))
                let desc = cleanText(copyStringAttr(el, kAXDescriptionAttribute as CFString))
                let name = !title.isEmpty ? title : desc

                if r.width >= 90 && r.height >= 28 && r.height <= 85
                    && r.minX >= winRect.minX - 5 && r.minX <= winRect.minX + 260
                    && r.maxY >= winRect.maxY - 95 && r.minY <= winRect.maxY
                    && name != "设置" && !isDoubaoButtonText(name) {
                    let bonus: CGFloat = (name.contains("免费体验") || name.contains("会员") || name.contains("专业版")) ? 1000 : 0
                    let score = r.minY + bonus
                    if score > bestScore {
                        bestScore = score
                        best = (el, CGPoint(x: r.midX, y: r.midY))
                    }
                }
            }

            if depth < 14 {
                var childrenVal: CFTypeRef?
                if AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &childrenVal) == .success,
                   let children = childrenVal as? [AXUIElement] {
                    for child in children { queue.append((child, depth + 1)) }
                }
            }
        }
        return best
    }

    static func findMenuItemInDoubao(pid: pid_t, keywords: [String]) -> (AXUIElement, CGPoint)? {
        guard Permissions.isAccessibilityTrusted(prompt: false) else { return nil }
        let appEl = AXUIElementCreateApplication(pid)
        var windowsVal: CFTypeRef?
        var roots: [AXUIElement] = []
        if AXUIElementCopyAttributeValue(appEl, kAXWindowsAttribute as CFString, &windowsVal) == .success,
           let ws = windowsVal as? [AXUIElement] {
            roots = ws
        }
        if roots.isEmpty {
            var winVal: CFTypeRef?
            if AXUIElementCopyAttributeValue(appEl, kAXMainWindowAttribute as CFString, &winVal) == .success,
               let w = winVal {
                roots = [w as! AXUIElement]
            }
        }

        for root in roots {
            var queue: [(AXUIElement, Int)] = [(root, 0)]
            var visited = 0
            while !queue.isEmpty && visited < 2000 {
                let (el, depth) = queue.removeFirst()
                visited += 1
                let title = cleanText(copyStringAttr(el, kAXTitleAttribute as CFString))
                let desc = cleanText(copyStringAttr(el, kAXDescriptionAttribute as CFString))
                let val = cleanText(copyStringAttr(el, kAXValueAttribute as CFString))
                let name = !title.isEmpty ? title : (!desc.isEmpty ? desc : val)

                if !name.isEmpty && !name.contains("关闭标签页"), let r = copyElementFrame(el), r.width >= 20, r.height >= 12 {
                    for kw in keywords {
                        if name == kw || (name.contains(kw) && name.count <= kw.count + 6) {
                            return (el, CGPoint(x: r.midX, y: r.midY))
                        }
                    }
                }
                if depth < 14 {
                    var childrenVal: CFTypeRef?
                    if AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &childrenVal) == .success,
                       let children = childrenVal as? [AXUIElement] {
                        for child in children { queue.append((child, depth + 1)) }
                    }
                }
            }
        }
        return nil
    }

    @discardableResult
    static func closeIncentiveTab(pid: pid_t) -> Bool {
        guard Permissions.isAccessibilityTrusted(prompt: false) else { return false }
        let appEl = AXUIElementCreateApplication(pid)
        var winVal: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXMainWindowAttribute as CFString, &winVal) == .success,
              let winObj = winVal else { return false }

        let rootWin = winObj as! AXUIElement
        var queue: [(AXUIElement, Int)] = [(rootWin, 0)]
        var visited = 0
        while !queue.isEmpty && visited < 450 {
            let (el, depth) = queue.removeFirst()
            visited += 1
            let title = cleanText(copyStringAttr(el, kAXTitleAttribute as CFString))
            let desc = cleanText(copyStringAttr(el, kAXDescriptionAttribute as CFString))
            let name = !title.isEmpty ? title : desc
            if name.contains("关闭标签页") && (name.contains("免费用豆包") || name.contains("豆包工作")) {
                return tryPressAxElement(el)
            }
            if depth < 12 {
                var childrenVal: CFTypeRef?
                if AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &childrenVal) == .success,
                   let children = childrenVal as? [AXUIElement] {
                    for child in children { queue.append((child, depth + 1)) }
                }
            }
        }
        return false
    }

    private static func copyBoolAttr(_ el: AXUIElement, _ attr: CFString, defaultValue: Bool) -> Bool {
        var val: CFTypeRef?
        guard AXUIElementCopyAttributeValue(el, attr, &val) == .success, let b = val as? Bool else {
            return defaultValue
        }
        return b
    }

    private static func tryDetectByAccessibility(pid: pid_t, roi: CGRect) -> DetectionResult {
        guard Permissions.isAccessibilityTrusted(prompt: false) else {
            return DetectionResult(outcome: .notFound, screenPoint: .zero, source: "AX", detail: "")
        }

        let appEl = AXUIElementCreateApplication(pid)
        var winVal: CFTypeRef?
        guard AXUIElementCopyAttributeValue(appEl, kAXMainWindowAttribute as CFString, &winVal) == .success,
              let winObj = winVal else {
            return DetectionResult(outcome: .notFound, screenPoint: .zero, source: "AX", detail: "")
        }

        let rootWin = winObj as! AXUIElement
        var queue: [(AXUIElement, Int)] = [(rootWin, 0)]
        var visited = 0
        let maxVisit = 450
        let maxDepth = 14
        var sawUiReady = false

        while !queue.isEmpty && visited < maxVisit {
            let (el, depth) = queue.removeFirst()
            visited += 1

            let title = cleanText(copyStringAttr(el, kAXTitleAttribute as CFString))
            let desc = cleanText(copyStringAttr(el, kAXDescriptionAttribute as CFString))
            let val = cleanText(copyStringAttr(el, kAXValueAttribute as CFString))
            let text = !title.isEmpty ? title : (!desc.isEmpty ? desc : val)

            if !sawUiReady && isDoubaoUiReadyText(text) {
                sawUiReady = true
            }

            if !text.isEmpty, let frame = copyElementFrame(el), frame.width > 4, frame.height > 4 {
                let center = CGPoint(x: frame.midX, y: frame.midY)
                if roi.contains(center) {
                    if isDoubaoAlreadySignedText(text) {
                        return DetectionResult(outcome: .alreadySignedIn, screenPoint: .zero, source: "AX", detail: "辅助功能检测到[\(text)]", uiReady: true)
                    }
                    if isDoubaoButtonText(text) {
                        return DetectionResult(outcome: .foundButton, screenPoint: center, source: "AX", detail: "辅助功能定位到按钮[\(text)]", axElement: el, uiReady: true)
                    }
                }
            }

            if depth < maxDepth {
                var childrenVal: CFTypeRef?
                if AXUIElementCopyAttributeValue(el, kAXChildrenAttribute as CFString, &childrenVal) == .success,
                   let children = childrenVal as? [AXUIElement] {
                    for child in children {
                        queue.append((child, depth + 1))
                    }
                }
            }
        }

        return DetectionResult(outcome: .notFound, screenPoint: .zero, source: "AX", detail: "", uiReady: sawUiReady || visited >= 30)
    }

    private static func copyStringAttr(_ el: AXUIElement, _ attr: CFString) -> String {
        var val: CFTypeRef?
        guard AXUIElementCopyAttributeValue(el, attr, &val) == .success, let str = val as? String else {
            return ""
        }
        return str
    }

    private static func copyElementFrame(_ el: AXUIElement) -> CGRect? {
        var posVal: CFTypeRef?
        var sizeVal: CFTypeRef?
        guard AXUIElementCopyAttributeValue(el, kAXPositionAttribute as CFString, &posVal) == .success,
              AXUIElementCopyAttributeValue(el, kAXSizeAttribute as CFString, &sizeVal) == .success,
              let posObj = posVal, let sizeObj = sizeVal else {
            return nil
        }
        var pt = CGPoint.zero
        var sz = CGSize.zero
        guard AXValueGetValue(posObj as! AXValue, .cgPoint, &pt),
              AXValueGetValue(sizeObj as! AXValue, .cgSize, &sz) else {
            return nil
        }
        return CGRect(origin: pt, size: sz)
    }

    private static func cleanText(_ text: String) -> String {
        return text.components(separatedBy: .whitespacesAndNewlines).joined()
    }

    private static func isDoubaoUiReadyText(_ text: String) -> Bool {
        if text.isEmpty { return false }
        return text.contains("免费体验")
            || text.contains("新对话")
            || text.contains("工作台")
            || text.contains("发消息")
            || text.contains("新工作任务")
            || text.contains("最近")
            || text.contains("今日签到")
            || text.contains("额度")
    }

    private static func isDoubaoAlreadySignedText(_ text: String) -> Bool {
        return ["已签到", "今日已签", "今日已签到", "今天已签到", "签到成功", "已签到，明日再来"].contains(text.trimmingCharacters(in: CharacterSet.punctuationCharacters))
    }

    private static func isDoubaoCardText(_ text: String) -> Bool {
        return text.contains("今日签到") || text.contains("签到领") || text.contains("200额度") || text.contains("完成工作任务")
    }

    private static func isDoubaoButtonText(_ text: String) -> Bool {
        if text.contains("已签") { return false }
        if text.contains("今日签到领") { return false }
        if text == "立即签到" || text == "马上签到" || text == "点击签到" || text == "签到" || text == "今日签到" {
            return true
        }
        if text.contains("立即签到") || text.contains("马上签到") || text.contains("点击签到") {
            return true
        }
        if text.contains("立即") && (text.contains("签") || text.contains("筌") || text.contains("到")) {
            return true
        }
        return false
    }

    private static func findBestButton(in hits: [OcrTextHit], anchor: OcrTextHit?) -> OcrTextHit? {
        var best: OcrTextHit?
        var bestDist = CGFloat.greatestFiniteMagnitude
        for h in hits where isDoubaoButtonText(h.text) {
            guard let anchor = anchor else { return h }
            let dy = h.screenCenter.y - anchor.screenCenter.y
            let dx = abs(h.screenCenter.x - anchor.screenCenter.x)
            if dy < -15 || dy > 240 || dx > 280 { continue }
            let dist = dx + dy * 1.5
            if dist < bestDist {
                bestDist = dist
                best = h
            }
        }
        return best
    }
}
