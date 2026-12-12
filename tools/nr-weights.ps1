# OptiScaler-F5 v0.1.42 / Optional-Model-Weights.zip. Only these original files belong in a release.
function Get-VerifiedNrWeightFiles([string]$Directory) {
    $hashes = [ordered]@{
        'Model-Weights-README.txt' = 'dc616afe542f285f0c19fbb421a183b2fc1139f296047ea13639e2264582184f'
        'Model-Weights-SHA256SUMS.txt' = '312992fd8dbe182e9873cbaefbb0a6c4259094720ccd4f4e5093f5d7ba958a82'
        'StrongB-FF7R-1250\WEIGHTS_CC_SMALL_FP8.B363EDC9.diff' = 'e97fb95665e8115921a8b22f166861325d0b831a608735de9f190488303e9328'
        'RealPhoto-R7-EMA500\WEIGHTS_CC_SMALL_FP8.B363EDC9.diff' = '6b081069edf04a52729606061e316bc6281cf85db5e1c3d416c7618db59ffa09'
    }
    foreach ($relative in $hashes.Keys) {
        $path = Join-Path $Directory $relative
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
            throw "缺少社区权重文件：$path。请按 README 准备 OptiScaler-F5 v0.1.42 的 Optional-Model-Weights.zip 并重新生成发布负载。"
        }
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $hashes[$relative]) {
            throw "社区权重文件 SHA256 不匹配：$path。请使用 OptiScaler-F5 v0.1.42 原始文件重新生成发布负载。"
        }
    }
    return $hashes.Keys
}
