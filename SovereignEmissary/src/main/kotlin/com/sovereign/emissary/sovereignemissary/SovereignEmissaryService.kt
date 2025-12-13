package com.sovereign.emissary.sovereignemissary

import com.intellij.openapi.components.Service
import io.netty.channel.ChannelHandlerContext
import io.netty.handler.codec.http.FullHttpRequest
import io.netty.handler.codec.http.QueryStringDecoder
import org.jetbrains.ide.RestService

// By adding ": RestService()", we are declaring our class as a child of RestService.
// It inherits all the capabilities of a service that can respond to web requests.
@Service
class SovereignEmissaryService : RestService() {
    override fun getServiceName(): String {
        return "sovereign-emissary"
    }

    override fun execute(
        urlDecoder: QueryStringDecoder,
        request: FullHttpRequest,
        context: ChannelHandlerContext
    ): String? {
        TODO("Not yet implemented")
    }

}